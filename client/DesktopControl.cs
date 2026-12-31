using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using System.Diagnostics;

/// <summary>Local Codex bridge. Only this Windows user/session, finite command vocabulary, no shell execution.</summary>
internal sealed class DesktopControl:IDisposable
{
    private static readonly string Address="EIKO.App."+Process.GetCurrentProcess().SessionId;
    private static readonly JsonSerializerOptions Format=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    private readonly CancellationTokenSource lifetime=new();
    private readonly CommandBar host;
    private const int TimeoutMs=45000;
    internal DesktopControl(CommandBar window){host=window;_ =Run(lifetime.Token);}
    internal static int Send(string[] arguments)
    {
        try{
            using var pipe=new NamedPipeClientStream(".",Address,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
            using var reader=new StreamReader(pipe);
            pipe.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(arguments)+"\n"));
            var reply=reader.ReadLineAsync().WaitAsync(TimeSpan.FromMilliseconds(TimeoutMs)).GetAwaiter().GetResult();
            if(reply==null)throw new IOException("EIKO 已关闭");
            return Output(reply,JsonNode.Parse(reply)?["ok"]?.GetValue<bool>()==true?0:1);
        }catch(Exception ex){return Output(JsonSerializer.Serialize(new{ok=false,error=ex.Message},Format),2);}
    }

    private static int Output(string result,int code)
    {
        using var stdout=Console.OpenStandardOutput();
        stdout.Write(Encoding.UTF8.GetBytes(result+"\n"));
        return code;
    }

    private async Task Run(CancellationToken stop)
    {
        while(!stop.IsCancellationRequested){
            try{
                using var pipe=new NamedPipeServerStream(Address,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                await Reply(pipe,stop).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){break;}
            catch(Exception ex){
                Trace.WriteLine(ex.Message);
                if(!stop.IsCancellationRequested)await Task.Delay(350).ConfigureAwait(false);
            }
        }
    }

    private async Task Reply(Stream stream,CancellationToken stop)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeoutMs-1000);
        string reply;
        try{
            var line=await ReadCommand(stream,deadline.Token).ConfigureAwait(false);
            var parts=JsonSerializer.Deserialize<string[]>(line)??[];
            if(parts.Length>6||parts.Any(value=>value==null))throw new ArgumentException("参数无效");
            var result=await host.InvokeAsync<object>(token=>new ValueTask<object>(host.DispatchControl(parts).WaitAsync(token)),deadline.Token).ConfigureAwait(false);
            reply=JsonSerializer.Serialize(new{ok=true,result},Format);
        }
        catch(Exception ex){reply=JsonSerializer.Serialize(new{ok=false,error=ex.Message},Format);}
        await stream.WriteAsync(Encoding.UTF8.GetBytes(reply+"\n"),stop).ConfigureAwait(false);
        await stream.FlushAsync(stop).ConfigureAwait(false);
    }

    private static async Task<string> ReadCommand(Stream stream,CancellationToken token)
    {
        byte[] bytes=new byte[65536];int used=0;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(3000);
        while(used<bytes.Length){
            int read=await stream.ReadAsync(bytes.AsMemory(used),limit.Token).ConfigureAwait(false);
            if(read==0)break;
            int end=Array.IndexOf(bytes,(byte)10,used,read);
            if(end>=0)return Encoding.UTF8.GetString(bytes,0,end);
            used+=read;
        }
        throw new InvalidDataException("命令为空或超过 64 KiB");
    }
    public void Dispose(){lifetime.Cancel();lifetime.Dispose();}
}

internal sealed partial class CommandBar
{
    internal Task<object> DispatchControl(string[] parts)
    {
        if(quitting||workspace==null||workspace.IsDisposed)throw new InvalidOperationException("请先打开 EIKO 工作台");
        return workspace.ControlAsync(parts);
    }
}

internal sealed partial class WorkspaceHome
{
    private static readonly string[] Pages=["start","chat","shelf","home","lab","mathlab","journal","bench","voice","computer"];
    private object Snapshot()=>new{page=selected,window=Text,visible=Visible,drawer=selected=="chat"?dock:"",
        chatReady=chat?.Ready==true,model=chat?.ModelLabel,voiceConnected=owner?.VoiceLive==true,mic=owner?.VoiceMic==true,
        tasks=owner?.WorkspaceJobs??0,turns=experiment?.TurnCount,layers=experiment?.LayerCount,
        pid=Environment.ProcessId,executable=Environment.ProcessPath};

    private static IEnumerable<object> VisibleControls(Control parent)
    {
        foreach(Control control in parent.Controls){
            if(!control.Visible)continue;
            if(control is Button or TextBox or ComboBox or RichTextBox or Label){
                var label=control.AccessibleName??(control is TextBoxBase?"":control.Text);
                yield return new{name=control.Name,role=control.GetType().Name,enabled=control.Enabled,label=label[..Math.Min(128,label.Length)]};
            }
            foreach(var child in VisibleControls(control))yield return child;
        }
    }

    internal async Task<object> ControlAsync(string[] parts)
    {
        switch(parts){
            case ["status"]:return Snapshot();
            case ["motion"]:return new{page=selected,home=chat?.hero.Pulse.Snapshot(),voice=(views.GetValueOrDefault("voice") as NativeVoice)?.field.Pulse.Snapshot()};
            case ["history","open"]:
                await SwitchPage("chat");await chat!.OpenThreadsAsync();
                return new{open=chat.ThreadDrawerOpen,count=chat.ThreadRows};
            case ["history","close"]:chat?.CloseThreads();return new{open=false};
            case ["reports",var report] when report.Length<=300:
                await SwitchPage("bench");
                var bench=(NativeBench)current!;
                await bench.SelectTab(4);
                return await bench.FilterReports(report);
            case ["view"]:return new{state=Snapshot(),controls=VisibleControls(this).Take(110).ToArray()};
            case ["show",var page] when Pages.Contains(page):await SwitchPage(page);break;
            case ["drawer",var name] when name is "paper" or "experiment" or "close":
                await SwitchPage("chat");await SetPanel(name=="close"?"":name);break;
            case ["search",var query] when query.Length<=400:
                await SwitchPage("shelf");return await ((NativeLibrary)current!).FindSources(query);
            case ["document",var id,var index] when int.TryParse(id,out int number)&&int.TryParse(index,out int pageNo):
                await SwitchPage("shelf");await ((NativeLibrary)current!).OpenDocumentAsync(number,pageNo);break;
            case ["pin",var doc,var loc] when int.TryParse(doc,out int docId)&&int.TryParse(loc,out int pageIndex):
                await SwitchPage("chat");
                return await chat!.ReferencePage(docId,pageIndex);
            case ["replay",var turn,var layer] when int.TryParse(turn,out int round)&&int.TryParse(layer,out int level):
                await SwitchPage("chat");await SetPanel("experiment");
                experiment!.MoveCursor(round,level);
                return new{turn=experiment.SelectedTurn,layer=experiment.SelectedLayer,norm=experiment.Value,question=experiment.Question,rawAnswer=experiment.Answer};
            case ["bench",var tab] when int.TryParse(tab,out int position)&&position is >=0 and <=6:
                await SwitchPage("bench");await ((NativeBench)current!).SelectTab(position);break;
            case ["threads"]:case ["thread",_]:case ["draft",_]:case ["read"]:case ["new"]:
                await SwitchPage("chat");return await chat!.Operate(parts);
            case ["help"]:return new{pages=Pages,commands="status | motion | view | history open|close | reports KEYWORD | show PAGE | search TEXT | document ID PAGE | drawer experiment|paper|close | pin ID PAGE | replay TURN LAYER | bench 0..6 | threads | thread UUID | read | new | draft TEXT"};
            default:throw new ArgumentException("不支持的指令，使用 --control help 查看");
        }
        return Snapshot();
    }
}

internal sealed partial class NativeChat
{
    internal async Task<object> ReferencePage(int id,int page)
    {
        if(id<1||page<1||working||pins.Count>=5)throw new InvalidOperationException("资料编号、数量或对话状态无效");
        var record=await Request($"library/page/{id}?page={page}");
        PinDocument(id,page);
        return new{id,page,title=record["title"]?.ToString(),count=pins.Count};
    }
    internal string? ModelLabel=>Model?["title"]?.ToString();
    internal async Task<object> Operate(string[] parts)
    {
        if(working && parts[0]!="read")throw new InvalidOperationException("对话忙，请稍后再操作");
        if(parts[0]=="threads")return await Request("threads?q=");
        if(parts[0]=="read")return new{threadId,title,turns=turns.Count,text=transcript.Text,streaming=stop!=null,pinCount=pins.Count};
        if(parts[0]=="draft"&&draft.TextLength!=0)throw new InvalidOperationException("已有草稿，请先新建会话");
        working=true;Describe();
        try{
            if(parts[0]=="thread")await OpenThread(parts[1]);
            if(parts[0]=="new")await NewThread();
            if(parts[0]=="draft"){draft.Text=parts[1];await SaveDraft();}
            return new{threadId,title,turns=turns.Count,draftLength=draft.TextLength};
        }finally{working=false;Describe();}
    }
}

internal sealed partial class NativeLibrary
{
    internal async Task<object> FindSources(string term)
    {
        query.Text=term;ToggleIndex(true);
        await Search();
        return new{count=rows.Items.Count,matches=rows.Items.Cast<Entry>().Take(10).Select(hit=>new{hit.Title,hit.Number,hit.Page}).ToArray()};
    }
}
