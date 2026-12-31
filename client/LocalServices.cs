using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text;

/// <summary>Probe both local services and launch only missing workers. O(processes + listeners).</summary>
internal static class LocalServices
{
    internal const string Home = "http://127.0.0.1:8797/";
    private const string Health = "http://127.0.0.1:19095/health";
    private static readonly HttpClient Client = new(new HttpClientHandler
        { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3) };

    /// <summary>Read bounded response markers matching launch.py.</summary>
    internal static async Task<bool> CheckEndpoint(string address, string marker)
    {
        try
        {
            using var response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead);
            using var timeout = new CancellationTokenSource(Client.Timeout);
            using var content = await response.Content.ReadAsStreamAsync();
            var buffer = new byte[8192];
            int count = await content.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
            return response.IsSuccessStatusCode && Encoding.UTF8.GetString(buffer, 0, count).Contains(marker);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            return false;
        }
    }

    /// <summary>Find the existing launcher relative to the published application.</summary>
    internal static string FindRoot()
    {
        if (WorkspacePaths.IsIntegrated) return WorkspacePaths.VoiceRoot;
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "launch.py"))) return folder.FullName;
        throw new FileNotFoundException("未找到同目录树下的 launch.py。");
    }

    /// <summary>Detect local Python workers without terminating or attaching to them.</summary>
    private static bool HasGateway()
    {
        dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
        dynamic service = locator.ConnectServer(".", @"root\cimv2");
        // Filter in WMI. Reading unrelated processes' CommandLine via dynamic COM can throw E_FAIL.
        const string query="SELECT ProcessId FROM Win32_Process WHERE Name LIKE 'python%.exe' "+
            "AND CommandLine LIKE '%gateway.py%'";
        foreach (object match in service.ExecQuery(query))return true;
        return false;
    }

    /// <summary>Check for a running model inside the project's own WSL distribution.</summary>
    private static bool HasEngine()
    {
        var distro=WorkspacePaths.Distro;
        var options=new ProcessStartInfo("wsl.exe")
            { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true };
        if(!string.IsNullOrWhiteSpace(distro)){options.ArgumentList.Add("-d");options.ArgumentList.Add(distro);}
        foreach(string arg in new[]{"--","pgrep","-f","^(.*/)?llama-omni-server( |$)"})
            options.ArgumentList.Add(arg);
        using var probe=Process.Start(options)!;
        if (!probe.WaitForExit(10000) || probe.ExitCode > 1 || probe.ExitCode < 0)
            throw new IOException($"无法确认 {distro} 进程状态。");
        return probe.ExitCode == 0;
    }

    /// <summary>Fail closed on an unresponsive worker or occupied port.</summary>
    private static void CheckAvailability(bool engine, bool gateway)
    {
        bool existingWorker = (!engine && HasEngine()) || (!gateway && HasGateway());
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
        bool occupied = listeners.Any(endpoint =>
            (!engine && endpoint.Port == 19095) || (!gateway && endpoint.Port == 8797));
        if (existingWorker || occupied)
            throw new IOException("已检测到进程或端口占用，服务尚未响应。请检查日志后重试。");
    }

    /// <summary>Keep worker ownership with the existing Python launcher.</summary>
    private static Process StartLauncher()
    {
        var options=new ProcessStartInfo(WorkspacePaths.Python,"-B launch.py"){
            WorkingDirectory=FindRoot(),UseShellExecute=false,CreateNoWindow=true};
        options.Environment["EIKO_RESEARCH_MAP"]=WorkspacePaths.MapRoot;
        return Process.Start(options)!;
    }

    private static string ReadStartupReason()
    {
        var path=Path.Combine(FindRoot(),"engine-start.log");
        if(!File.Exists(path))return "";
        try{
            var issue=File.ReadLines(path).Take(20).FirstOrDefault(line=>line.StartsWith("EIKO: "));
            if(issue==null)return "";
            var memory=System.Text.RegularExpressions.Regex.Match(issue,@"RAM of (\d+)/(\d+) MiB");
            if(memory.Success)
                return $"内存不足，已停止加载。Windows 需可用 {memory.Groups[1].Value} MiB，WSL 需可用 {memory.Groups[2].Value} MiB。请释放内存或增加显卡分担。";
            return issue[..Math.Min(issue.Length,240)];
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){
            Trace.WriteLine(error.Message);
            return "";
        }
    }

    /// <summary>Connect once, without automatic restarts or service shutdown on exit.</summary>
    internal static async Task EnsureReady(bool verifyOnly, CancellationToken cancellation, Action<string> report)
    {
        report("正在检查本地引擎…");
        bool engine = await CheckEndpoint(Health, "comni");
        report("正在检查通话服务…");
        bool gateway = await CheckEndpoint(Home+"resources", "ram_total");
        if (engine && gateway) return;
        if (verifyOnly) throw new IOException("服务不可用。");
        report("正在检查进程和端口…");
        await Task.Run(() => CheckAvailability(engine, gateway), cancellation);
        cancellation.ThrowIfCancellationRequested();
        report("正在启动本地服务…");
        using var launcher = StartLauncher();
        for (int attempt = 0; attempt < 90; attempt++)
        {
            await Task.Delay(1000, cancellation);
            engine = await CheckEndpoint(Health, "comni");
            if (engine && await CheckEndpoint(Home+"resources", "ram_total")) return;
            report(engine ? "正在等待通话服务就绪…" : "正在等待本地引擎就绪…");
            if (launcher.HasExited){
                string reason=engine?"":ReadStartupReason();
                if(reason.Length>0)throw new IOException(reason);
                break;
            }
        }
        throw new IOException("启动未完成，请检查 engine.log 和 gateway.log。");
    }
}
