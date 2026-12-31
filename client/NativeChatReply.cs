using System.Text.Json.Nodes;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Diagnostics;
using System.Text.RegularExpressions;

internal sealed partial class NativeChat
{
    private static readonly string[] Modes=["auto","only","tool","off"];
    private static readonly string[] Styles=["brief","normal","detail","deep"];
    private bool PreventEcho=>guard&&!Regex.IsMatch(draft.Text,"原样|逐字|照抄|复述|重发|完整代码|verbatim|repeat exactly",RegexOptions.IgnoreCase);

    private async Task Generate()
    {
        if(!Loaded||string.IsNullOrWhiteSpace(draft.Text)&&images.Count==0)return;
        if(images.Count>0&&!Model!["vision"]!.GetValue<bool>())throw new IOException("请先切换图文模型，或点击图片移除。");
        var question=new JsonObject{["role"]="user",["content"]=draft.Text,["images"]=images.DeepClone()};
        stop=new();Describe();draft.ReadOnly=true;
        try{
            dirty=true;await SaveDraft();
            var reply=await StreamAnswer(question,false,stop.Token);
            if(PreventEcho&&Copied(reply)){
                summary="检测到复读，重新生成";Describe();
                await WaitForEngine(stop.Token);
                reply=await StreamAnswer(question,true,stop.Token);
                if(Copied(reply))throw new IOException("重复回答已停止，问题已保留");
            }
            turns.Add(question);turns.Add(reply);
            if(stats["replyModels"] is not JsonObject)stats["replyModels"]=new JsonObject();
            stats["replyModels"]![((turns.Count)-1).ToString()]=Number;
            images=new();draft.Clear();await RenderImages();RenderHistory();
            dirty=true;await SaveDraft();
        }
        catch{RenderHistory();throw;}
        finally{stop.Dispose();stop=null;if(!IsDisposed){Arrange();await RefreshStatus();}}
    }

    private static async Task WaitForEngine(CancellationToken token)
    {
        for(int i=0;i<30;i++){
            await Task.Delay(120,token);
            if((await Request("models"))["phase"]?.ToString()=="ready")return;
        }
        throw new IOException("模型仍忙，问题已保留");
    }

    private bool Copied(JsonObject reply)
    {
        if(reply["repeat"]!=null)return true;
        string answer=reply["content"]!.ToString().Trim();
        return answer.Length>=180&&turns.TakeLast(12).Any(row=>row!["role"]!.ToString()=="assistant"&&row["content"]!.ToString().Trim()==answer);
    }

    private static bool Repeating(StringBuilder buffer)
    {
        const int minRepeated=180,maxSpan=1024;
        if(buffer.Length<minRepeated)return false;
        int length=Math.Min(buffer.Length,maxSpan*4);
        var tail=buffer.ToString(buffer.Length-length,length).AsSpan();
        if(tail.Contains("~~~",StringComparison.Ordinal)||tail.Contains("\x60\x60\x60",StringComparison.Ordinal))return false;
        for(int span=1;span<=length/4;span++){
            int count=Math.Max(4,(minRepeated+span-1)/span);
            int total=span*count;
            if(total>length||tail[^span]!=tail[^(span*2)]||tail[^span..].Trim().Length==0)continue;
            if(tail[^total..^span].SequenceEqual(tail[(length-total+span)..]))return true;
        }
        return false;
    }

    private JsonArray PrepareMessages(JsonObject question)
    {
        var result=new JsonArray();
        bool visual=Model!["vision"]!.GetValue<bool>();
        var seen=new HashSet<string>();
        foreach(var row in turns.OfType<JsonNode>().Reverse()){
            string content=row["content"]!.ToString(),role=row["role"]!.ToString();
            if(PreventEcho&&role=="assistant"&&content.Length>=180&&!seen.Add(content))content="[与之后的回答重复，已合并]";
            if(!visual&&row["images"] is JsonArray {Count:>0})content+="\n[历史图片未传入文字模型]";
            result.Add(new JsonObject{["role"]=role,["content"]=content,["images"]=visual?row["images"]?.DeepClone()??new JsonArray():new JsonArray()});
        }
        var ordered=new JsonArray(result.Reverse().Select(row=>row!.DeepClone()).ToArray());
        ordered.Add(question.DeepClone());return ordered;
    }

    private object Payload(JsonObject question,bool retry)
    {
        var prompt=prompts.GetValueOrDefault(Number,snapshot!["default_prompt"]!.ToString());
        if(PreventEcho)prompt+="\n按最新用户问题与更正回答，避免重复旧答。";
        if(retry)prompt+="\n上一回答发生复读，请用新思路回答本次请求。";
        var previous=(turns.LastOrDefault()?["sources"] as JsonArray)?.OfType<JsonNode>()
            .Where(row=>row["number"]!=null).Take(5).Select(row=>new{number=row["number"],page=row["page"]??1});
        return new{model=Number,messages=PrepareMessages(question),thread_id=threadId,
            library=Modes[library.SelectedIndex],pins,previous=previous?.ToArray()??[],
            cross_session=recall&&library.SelectedIndex!=1,reply_style=Styles[style.SelectedIndex],system_prompt=prompt};
    }

    private async Task<JsonObject> StreamAnswer(JsonObject question,bool retry,CancellationToken token)
    {
        RenderHistory();Arrange();
        BeginTurn(true);WriteBody(question);BeginTurn(false);transcript.ScrollToCaret();
        using var request=new HttpRequestMessage(HttpMethod.Post,"chat"){Content=JsonContent.Create(Payload(question,retry))};
        using var response=await Http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        await Validate(response);
        await using var stream=await response.Content.ReadAsStreamAsync(token);
        using var reader=new StreamReader(stream);
        var reply=new JsonObject{["role"]="assistant"};
        var buffer=new StringBuilder();
        var clock=Stopwatch.StartNew();int written=0,nextProbe=180;
        bool detect=PreventEcho;
        while(await reader.ReadLineAsync(token) is string line){
            if(string.IsNullOrWhiteSpace(line))continue;
            var entry=JsonNode.Parse(line)!;
            if(entry["error"]!=null)throw new IOException(entry["error"]!.ToString());
            if(entry["sources"]!=null)reply["sources"]=entry["sources"]!.DeepClone();
            if(entry["done"]?.GetValue<bool>()==true&&buffer.Length>0){reply["content"]=buffer.ToString();return reply;}
            buffer.Append(entry["text"]?.ToString());
            if(detect&&buffer.Length>=nextProbe){
                if(Repeating(buffer))return new JsonObject{["repeat"]=true};
                nextProbe=buffer.Length+48;
            }
            if(clock.ElapsedMilliseconds>=40){
                transcript.AppendText(buffer.ToString(written,buffer.Length-written));
                written=buffer.Length;clock.Restart();
            }
            if(entry["timings"]?["predicted_per_second"]!=null)summary=$"{entry["timings"]!["predicted_per_second"]!.GetValue<double>():0.0} token/s";
        }
        throw new IOException("生成中断或模型输出为空，问题已保留");
    }
}
