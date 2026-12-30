using System.Runtime.InteropServices;

internal sealed partial class CommandBar
{
    [DllImport("user32.dll")] private static extern nint SetActiveWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetActiveWindow();
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(nint handle,int type,System.Text.StringBuilder name,int size,out int length);

    internal static int VerifyFocus()
    {
        var name=new System.Text.StringBuilder(256);
        if(!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,name,512,out _) ||
           !name.ToString().StartsWith("Omni_",StringComparison.Ordinal))return 2;
        using var peer=new TestSurface();
        using var bar=new CommandBar(true,true);
        var journal=new List<string>();
        bar.Shown+=async (_,_)=>{
            try{peer.Show();await bar.ExerciseFocus(peer,journal);}
            catch(Exception error){journal.Add(error.ToString());bar.ExitStatus=1;}
            finally{bar.quitting=true;bar.Close();}
        };
        Application.Run(bar);
        File.WriteAllLines(Path.Combine(AppContext.BaseDirectory,"focus-check.txt"),journal);
        return bar.ExitStatus;
    }

    private async Task ExerciseFocus(Form peer,List<string> journal)
    {
        SetActiveWindow(Handle);
        OpenComposer();
        prompt.Text="未提交的草稿";
        prompt.Select(2,3);
        await Task.Delay(200);
        int initial=Width;
        CheckPin("输入框",journal);
        SetActiveWindow(peer.Handle);
        await Task.Delay(350);
        CheckPin("失焦缩小",journal);
        if(!IdleOrb || !mark.Visible || prompt.Visible || initial<=Width || GetActiveWindow()!=peer.Handle)
            throw new InvalidOperationException("Idle fold did not preserve peer focus");
        Snapshot("folded");
        SetActiveWindow(Handle);
        ToggleComposer();
        await Task.Delay(350);
        CheckPin("再次展开",journal);
        if(Width!=initial || prompt.Text!="未提交的草稿" || prompt.SelectionStart!=2 || prompt.SelectionLength!=3)
            throw new InvalidOperationException("Draft or selection not restored");
        await ExerciseRunningFocus(peer,journal);
        VerifyApprovalFocus(peer,journal);
    }

    /// <summary>Change active HWND during a running task and reverse the transition.</summary>
    private async Task ExerciseRunningFocus(Form peer,List<string> journal)
    {
        running["focus"]="处理任务";
        ResizeBar();
        SetActiveWindow(peer.Handle);
        await Task.Delay(380);
        CheckPin("任务失焦",journal);
        if(!mark.Visible || !stop.Visible || prompt.Visible || !Working)
            throw new InvalidOperationException("Background task controls");
        SetActiveWindow(Handle);
        OpenComposer();
        await Task.Delay(75);
        SetActiveWindow(peer.Handle);
        await Task.Delay(380);
        CheckPin("反向收起",journal);
        if(!Resting || motion.Enabled || prompt.Visible || !Working || GetActiveWindow()!=peer.Handle)
            throw new InvalidOperationException("Reversal changed focus or job");
        running.Clear();
        SetActiveWindow(Handle);
        OpenComposer();
        await Task.Delay(350);
    }

    private void VerifyApprovalFocus(Form peer,List<string> journal)
    {
        approval=expanded=true;
        ResizeBar();
        SetActiveWindow(peer.Handle);
        if(!allow.Visible || !deny.Visible || IdleOrb)throw new InvalidOperationException("Approval hidden");
        CheckPin("失焦保留审批",journal);
        approval=false;
        EndCall("已断开");
    }
}
