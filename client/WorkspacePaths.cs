using System.Diagnostics;
using System.Text.Json;

/// <summary>Resolve the workspace relative to the packaged app, with no remote services.</summary>
internal static class WorkspacePaths
{
    internal const string Library = "http://127.0.0.1:8796/";
    internal static readonly bool IsIntegrated = File.Exists(Path.Combine(AppContext.BaseDirectory,"configs","eiko.json"));
    private static readonly string Source=FindSource();
    internal static readonly string MapRoot=ResolveMap();
    internal static readonly string Project=Directory.GetParent(MapRoot)!.FullName;
    internal static string VoiceRoot=>ReadPath("voiceRoot",Source);
    internal static string StoreRoot=>ReadPath("storeRoot",Path.Combine(Project,"models"));
    internal static string? Distro=>Setting("EIKO_DISTRO","distro");
    internal static bool HasResearch=>File.Exists(Path.Combine(MapRoot,"chat_local.py"));
    internal static string Python=>Environment.GetEnvironmentVariable("EIKO_PYTHON")
        ??LocalPython(VoiceRoot)??"python.exe";
    internal static string ResearchPython=>Environment.GetEnvironmentVariable("EIKO_RESEARCH_PYTHON")
        ??LocalPython(Project)??Python;
    internal static readonly string Bench = ReadBenchAddress();

    private static string? LocalPython(string root)
    {
        string program=Path.Combine(root,".venv","Scripts","python.exe");
        return File.Exists(program)?program:null;
    }

    private static string FindSource()
    {
        if(IsIntegrated)return AppContext.BaseDirectory;
        for(var folder=new DirectoryInfo(AppContext.BaseDirectory);folder!=null;folder=folder.Parent)
            if(File.Exists(Path.Combine(folder.FullName,"launch.py")))return folder.FullName;
        return AppContext.BaseDirectory;
    }

    private static string? Setting(string variable,string key)
    {
        if(Environment.GetEnvironmentVariable(variable) is {Length:>0} configured)return configured;
        string file=Path.Combine(VoiceRoot,".eiko.local.json");
        if(!File.Exists(file))return null;
        using var settings=JsonDocument.Parse(File.ReadAllText(file));
        return settings.RootElement.TryGetProperty(key,out var value)?value.GetString():null;
    }

    private static string ResolveMap()
    {
        if(IsIntegrated)return Path.Combine(AppContext.BaseDirectory,"research_map");
        string? path=Environment.GetEnvironmentVariable("EIKO_RESEARCH_MAP");
        var file=Path.Combine(Source,".eiko.local.json");
        if(string.IsNullOrWhiteSpace(path)&&File.Exists(file)){
            using var settings=JsonDocument.Parse(File.ReadAllText(file));
            if(settings.RootElement.TryGetProperty("researchMap",out var entry))path=entry.GetString();
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(string.IsNullOrWhiteSpace(path)?"research_map":path,Source));
    }

    private static string ReadBenchAddress()
    {
        var path=Path.Combine(Project,"configs","runtime.json");
        if(File.Exists(path))
        {
            using var config=JsonDocument.Parse(File.ReadAllBytes(path));
            if(config.RootElement.TryGetProperty("workspace",out var workspace)
                && workspace.TryGetProperty("public_port",out var port)
                && port.TryGetInt32(out int number) && number is >0 and <=65535)
                return $"http://127.0.0.1:{number}/";
        }
        return "http://127.0.0.1:18766/";
    }

    private static string ReadPath(string key, string fallback)
    {
        string file = Path.Combine(Project,"configs","eiko.json");
        if (!File.Exists(file)) return fallback;
        using var config = JsonDocument.Parse(File.ReadAllBytes(file));
        if(!config.RootElement.TryGetProperty(key,out var value))return fallback;
        string? path=value.GetString();
        if (string.IsNullOrEmpty(path))
            throw new InvalidDataException("请检查 configs/eiko.json 的目录配置");
        return Path.GetFullPath(path,Project);
    }

    internal static Task<bool> HasLibrary() => LocalServices.CheckEndpoint(Library+"library/stats","research_pdfs");
    private static Task<bool> HasBench() => LocalServices.CheckEndpoint(Bench+"api/chat/status","completed_turns");

    internal static async Task EnsureLibrary()
    {
        if (await HasLibrary()) return;
        if(!HasResearch)throw new IOException("需要独立研究服务。请配置 EIKO_RESEARCH_MAP 或连接已有的本地服务。");
        var python=Python;
        await RunHelper(python, VoiceRoot, ["-B", "research_service.py"]);
        if (!await HasLibrary()) throw new IOException("知识库尚未就绪，请检查本地研究服务。");
    }

    internal static async Task EnsureBench()
    {
        if (!await HasBench())
        {
            await RunHelper(ResearchPython, Project,
                            ["-B","-m","stream_memory.project_service","ui","--root",Project]);
            for (int attempt=0; attempt<12 && !await HasBench(); attempt++) await Task.Delay(500);
            if (!await HasBench()) throw new IOException("研究控制台未就绪，请查看工作台日志。");
        }

    }

    private static async Task RunHelper(string program, string root, string[] args)
    {
        var options = new ProcessStartInfo(program) {
            UseShellExecute=false, WorkingDirectory=root, CreateNoWindow=true,
            RedirectStandardError=true, StandardErrorEncoding=System.Text.Encoding.UTF8
        };
        foreach (string argument in args) options.ArgumentList.Add(argument);
        options.Environment["EIKO_RESEARCH_MAP"]=MapRoot;
        options.Environment["PYTHONUTF8"]="1";
        using var helper=Process.Start(options) ?? throw new IOException("本地服务启动器不可用");
        var errors=helper.StandardError.ReadToEndAsync();
        await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(55));
        string detail=(await errors).Trim();
        if (helper.ExitCode!=0) throw new IOException(detail.Split('\n').LastOrDefault() ?? "本地服务未就绪");
    }

    internal static void OpenFolder(string target)
    {
        if (!Directory.Exists(target)) throw new DirectoryNotFoundException(target);
        Process.Start(new ProcessStartInfo(target) { UseShellExecute=true })?.Dispose();
    }
}
