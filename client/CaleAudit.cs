using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>Offline Cale CPU audit. Linear in text size plus label checks. No imported code executes.</summary>
internal static class CaleAudit
{
    internal const string Revision="a2c0a5f1e4fbc1ad5eaf836d8ae57fe6aa14ee4d";
    internal const string Specialist="prototypes/examples/custom_specialist_example.json";
    internal const string Micro="prototypes/examples/custom_micro_jev_example.json";
    internal static readonly Dictionary<string,string> Sources=ReadSources();
    private static readonly HashSet<string> StopWords=ReadStopWords();
    private const int Span=6;
    private static Dictionary<string,string> ReadSources()
    {
        using var resource=typeof(CaleAudit).Assembly.GetManifestResourceStream("CaleSources")!;
        using var stream=new GZipStream(resource,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream)!;
    }

    private static HashSet<string> ReadStopWords()
    {
        string code=Sources["labs/decomposition/hyperlab/smorgasbord/audit.py"];
        string block=code.Split("STOPWORDS:")[1].Split('}')[0];
        return Regex.Matches(block,"\"([a-z]+)\"").Select(match=>match.Groups[1].Value).ToHashSet();
    }

    private static string RequireText(JsonNode? value)
    {
        if(value is JsonValue scalar&&scalar.TryGetValue<string>(out var text)&&!string.IsNullOrWhiteSpace(text))return text;
        throw new InvalidDataException("样本、类别与名称必须是非空字符串");
    }

    private static JsonArray RequireList(JsonObject spec,string key)
    {
        if(spec[key] is JsonArray {Count:>0} rows)return rows;
        throw new InvalidDataException($"请填写 {key} 数组，至少需要一项");
    }

    private static string[] Pairs(JsonObject spec,string key,string[] labels)
    {
        var rows=RequireList(spec,key);
        var texts=new List<string>();
        var counts=labels.ToDictionary(label=>label,_=>0);
        foreach(var row in rows){
            if(row is not JsonArray {Count:2} pair||!counts.ContainsKey(RequireText(pair[1])))
                throw new InvalidDataException($"{key} 第 {texts.Count+1} 条需要 [文本, 已声明的类别]");
            counts[RequireText(pair[1])]++;
            texts.Add(RequireText(pair[0]));
        }
        if(key=="donors"&&counts.Values.Min()<2)throw new InvalidDataException("每个类别至少需要两条供体样本");
        return texts.ToArray();
    }

    private static (string[],string[]) Samples(JsonObject spec,string mode)
    {
        if(mode is "specialist_4b" or "specialist_6b" or "specialist_10b"){
            var donors=RequireList(spec,"donor_prompts").Select(RequireText).ToArray();
            var tests=RequireList(spec,"eval_prompts").Select(row=>RequireText((row as JsonObject)?["prompt"])).ToArray();
            return (donors,tests);
        }
        if(mode is not ("micro_jev_1p0" or "micro_jev_0p5" or "micro_jev_0p1"))
            throw new InvalidDataException("不支持的 mode，请参考内置示例");
        var labels=RequireList(spec,"choices").Select(RequireText).ToArray();
        if(labels.Length<2||labels.Distinct().Count()!=labels.Length)throw new InvalidDataException("choices 至少需要两个不同的类别，不能重复");
        if(!RequireText(spec["prompt_template"]).Contains("{input}"))throw new InvalidDataException("模板缺少 {input}");
        return (Pairs(spec,"donors",labels),Pairs(spec,"eval_items",labels));
    }

    private static IEnumerable<string> Phrases(string text,bool strip)
    {
        string value=text.Trim().ToLowerInvariant();
        yield return "全文 "+value;
        if(strip)foreach(string prefix in new[]{"you are a strict socratic tutor. guide the student with questions and never reveal the final answer.\n","you are a strict socratic tutor. a student asks: "})
            if(value.StartsWith(prefix,StringComparison.Ordinal)){value=value[prefix.Length..];break;}
        var words=Regex.Matches(value,@"[a-z0-9_]+").Select(match=>match.Value).ToArray();
        for(int i=0;i<=words.Length-Span;i++){
            var phrase=words[i..(i+Span)];
            if(phrase.Count(word=>word.Length>=5&&!StopWords.Contains(word))>=2)yield return string.Join(' ',phrase);
        }
        foreach(Match run in Regex.Matches(value,@"[\u3400-\u9fff]{6,}"))
            for(int j=0;j<=run.Length-Span;j++)yield return value.Substring(run.Index+j,Span);
    }

    internal static JsonObject Evaluate(string json)
    {
        if(JsonNode.Parse(json) is not JsonObject spec)throw new InvalidDataException("请填写 JSON 对象");
        string name=RequireText(spec["name"]);
        if(!Regex.IsMatch(name,@"\A[a-zA-Z0-9_-]{2,64}\z"))throw new InvalidDataException("name 需为 2–64 位英文、数字、下划线或短横线");
        string mode=spec["mode"]==null?"specialist_6b":RequireText(spec["mode"]);
        var (donors,tests)=Samples(spec,mode);
        var bank=new Dictionary<string,int>();
        for(int i=0;i<donors.Length;i++)
            foreach(string phrase in Phrases(donors[i],true))bank.TryAdd(phrase,i+1);
        var hits=new JsonArray();
        for(int i=0;i<tests.Length;i++){
            string? first=Phrases(tests[i],!mode.StartsWith("micro_")).FirstOrDefault(bank.ContainsKey);
            if(first!=null)hits.Add(new JsonObject{["eval"]=i+1,["donor"]=bank[first],["match"]=first});
        }
        return new JsonObject{["name"]=name,["mode"]=mode,["donors"]=donors.Length,["eval"]=tests.Length,
            ["collisions"]=hits,["ok"]=hits.Count==0,["revision"]=Revision};
    }
}
