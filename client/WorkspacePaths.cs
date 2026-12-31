using System.Diagnostics;
using System.Text.Json;

/// <summary>Resolve the workspace relative to the packaged app, with no remote services.</summary>
internal static class WorkspacePaths
{
    internal const string Library = "http://127.0.0.1:8796/";
    internal static readonly bool IsIntegrated = File.Exists(Path.Combine(AppContext.BaseDirectory,"configs","eiko.json"));
    internal static readonly string Project = IsIntegrated ? AppContext.BaseDirectory :
        Path.GetDirectoryName(Environment.GetEnvironmentVariable("EIKO_RESEARCH_MAP")
            ?? @"F:\研究\stream-memory-lab\research_map")!;
    internal static string VoiceRoot => ReadPath("voiceRoot", @"E:\stream-memory-lab\toolchains\omni");
    internal static string StoreRoot => ReadPath("storeRoot", @"H:\stream-memory-lab");
    internal static readonly string Bench = ReadBenchAddress();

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
        string? path = config.RootElement.GetProperty(key).GetString();
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("请检查 configs/eiko.json 的目录配置");
        return path;
    }

    internal static Task<bool> HasLibrary() => LocalServices.CheckEndpoint(Library+"library/stats","research_pdfs");
    private static Task<bool> HasBench() => LocalServices.CheckEndpoint(Bench+"api/chat/status","completed_turns");

    internal static async Task EnsureLibrary()
    {
        if (await HasLibrary()) return;
        var python = Environment.GetEnvironmentVariable("EIKO_PYTHON") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         @"Programs\Python\Python310\python.exe");
        await RunHelper(python, VoiceRoot, ["-B", "research_service.py"]);
        if (!await HasLibrary()) throw new IOException("知识库尚未就绪，请检查本地研究服务。");
    }

    internal static async Task EnsureBench()
    {
        if (!await HasBench())
        {
            await RunHelper(Path.Combine(Project,@".venv\Scripts\python.exe"), Project,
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
        options.Environment["EIKO_RESEARCH_MAP"]=Path.Combine(Project,"research_map");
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
