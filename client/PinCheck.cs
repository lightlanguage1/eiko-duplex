using System.Runtime.InteropServices;

internal sealed partial class CommandBar
{
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window,uint direction);
    private const uint PreviousWindow=3;
    private sealed class TestSurface : Form
    {
        protected override bool ShowWithoutActivation=>true;
    }

    /// <summary>Real HWND checks confined to two temporary process-owned windows.</summary>
    internal static int VerifyPin()
    {
        using var surface=new TestSurface{ShowInTaskbar=false,Opacity=0};
        using var bar=new CommandBar(true,true){Text="EIKO · 置顶验证"};
        var journal=new List<string>();
        bar.Shown+=async (_,_)=>{
            try{await bar.ExercisePin(surface,journal);}
            catch(Exception error){journal.Add(error.ToString());bar.ExitStatus=1;}
            finally{bar.quitting=true;bar.Close();}
        };
        Application.Run(bar);
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"pin-check.txt"),journal);
        return bar.ExitStatus;
    }

    private async Task ExercisePin(Form surface,List<string> journal)
    {
        await Task.Delay(250);
        CheckPin("显示",journal);
        surface.Show();
        OnDeactivate(EventArgs.Empty);
        await Task.Delay(150);
        CheckPin("失焦回调",journal);
        for(var previous=GetWindow(Handle,PreviousWindow);previous!=0;previous=GetWindow(previous,PreviousWindow))
            if(previous==surface.Handle)throw new InvalidOperationException("Peer covered bar");
        var minimize=Message.Create(Handle,SystemCommand,MinimizeCommand,0);
        WndProc(ref minimize);
        await Task.Delay(120);
        CheckPin("任务栏最小化请求",journal);
        await TestRecovery(journal);
        RecreateHandle();
        await Task.Delay(240);
        CheckPin("重建窗口",journal);
        Hide();
        await Task.Delay(140);
        if(Visible)throw new InvalidOperationException("Explicit hide ignored");
        Show();
        await Task.Delay(120);
        CheckPin("托盘恢复",journal);
    }

    private async Task TestRecovery(List<string> journal)
    {
        var before=GetForegroundWindow();
        if(!SetWindowPos(Handle,-2,0,0,0,0,KeepBoundsAndFocus) || Pinned)
            throw new InvalidOperationException("Could not inject loss of topmost style");
        await Task.Delay(200);
        CheckPin("移除置顶标记后自动恢复",journal);
        if(GetForegroundWindow()==Handle && before!=Handle)throw new InvalidOperationException("Unexpected focus");
    }

    private void CheckPin(string name,List<string> journal)
    {
        journal.Add($"{name} width={Width} visible={Visible}, topmost={Pinned}, minimized={IsIconic(Handle)}, focus={GetForegroundWindow()==Handle}, DComp={renderer.Active}");
        if(!Visible || !Pinned || IsIconic(Handle))throw new InvalidOperationException(name);
    }
}
