using System.Text;
using System.Text.Json;

/// <summary>Offline drawing smoke check, optionally send one typed turn with silent input.</summary>
internal static class NativeCheck
{
    internal static int Run(bool dialog,bool voice)
    {
        string logPath=Path.Combine(AppContext.BaseDirectory,"verify-error.log");
        File.WriteAllText(logPath,string.Empty);
        using var bar=new CommandBar(true);
        bar.Opacity=0;
        bar.Show();
        Application.DoEvents();
        try { bar.CaptureStates(); }
        catch(Exception error){
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"verify-error.log"),error.ToString());
            return 4;
        }
        if(dialog){
            try {bar.CheckTypedCommand();}
            catch(Exception error){
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"verify-error.log"),error.ToString());
                return 5;
            }
        }
        bar.Hide();
        if (AppDomain.CurrentDomain.GetAssemblies().Any(assembly=>assembly.FullName!.Contains("WebView2")))return 3;
        if(!voice)return 0;
        try { return Task.Run(VerifyVoice).GetAwaiter().GetResult(); }
        catch(Exception error) {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"native-test.txt"),error.Message);
            return 1;
        }
    }

    private static async Task<int> VerifyVoice()
    {
        using var source=new NativeSession();
        var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string log=Path.Combine(AppContext.BaseDirectory,"native-voice.log");
        File.WriteAllText(log,"");
        source.Packet+=packet=>{
            string kind=packet.GetProperty("type").GetString()!;
            if(kind=="ready")ready.TrySetResult(true);
            if(kind is "text" or "task" or "error") File.AppendAllText(log,packet.ToString()+Environment.NewLine);
        };
        byte[] samples=await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory,"voice-input.pcm"));
        await source.ConnectAsync();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(25));
        for(int i=0;i<17;i++){
            var block=new byte[32000];
            if(i*block.Length<samples.Length)
                samples.AsSpan(i*block.Length,Math.Min(block.Length,samples.Length-i*block.Length)).CopyTo(block);
            source.PushFrame(block);await Task.Delay(1000);
        }
        return 0;
    }

}
