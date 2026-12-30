using System.Diagnostics;
internal sealed partial class CommandBar
{
    private bool replaying;
    private int ExitStatus;
    private static readonly string LiveLog=Path.Combine(AppContext.BaseDirectory,"call-check.txt");
    internal static int LiveCheck()
    {
        using var window=new CommandBar(true,true){ShowInTaskbar=true,Text="EIKO · 连接检查"};
        window.Location=new Point(window.Left+80,window.Top+110);
        window.Shown+=async (_,_)=>{
            try { await window.PlayCheck(); }
            catch(Exception error){ File.AppendAllText(LiveLog,error.ToString());window.ExitStatus=1; }
            finally {window.quitting=true;window.Close();}
        };
        Application.Run(window);
        return window.ExitStatus;
    }

    private async Task PlayCheck()
    {
        string path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","desktop","voice-input.pcm"));
        byte[] sample=File.ReadAllBytes(path);
        File.WriteAllText(LiveLog,$"composition={renderer.Active} fallback={nativeFailed}\n");
        await LocalServices.EnsureReady(true,lifetime.Token,Status);
        available=true;
        await Task.Delay(5000);
        go.PerformClick();
        var clock=Stopwatch.StartNew();
        while(!ready && clock.Elapsed.TotalSeconds<25)await Task.Delay(100);
        if(!ready)throw new TimeoutException(statusText);
        for(int i=0;i<22;i++){
            byte[] block=new byte[32000];
            if(i*block.Length<sample.Length)
                sample.AsSpan(i*block.Length,Math.Min(block.Length,sample.Length-i*block.Length)).CopyTo(block);
            for(int j=0;j<10;j++){
                float peak=0;
                for(int k=j*3200;k<(j+1)*3200;k+=2)
                    peak=Math.Max(peak,Math.Abs((float)BitConverter.ToInt16(block,k))/32768f);
                UpdateLevel(peak);
                await Task.Delay(92);
            }
            SendFrame(block);
            await ObserveSecond(i);
        }
        OpenComposer();
        await Task.Delay(6000);
        Collapse();
        await Task.Delay(3500);
        stop.PerformClick();
        await Task.Delay(1800);
        File.AppendAllText(LiveLog,history.ToString());
        EndCall("已断开");
    }

    private async Task ObserveSecond(int index)
    {
        await Task.Delay(70);
        File.AppendAllText(LiveLog,$"DComp={renderer.Active} {index} {state.Text} {Bounds} orb={mark.Visible} edit={prompt.Visible} stop={stop.Visible}\n");
    }
}
