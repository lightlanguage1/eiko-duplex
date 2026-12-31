using System.Runtime.InteropServices;
using System.Text.Json;
using Timer = System.Windows.Forms.Timer;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if(args.FirstOrDefault()=="--control")return DesktopControl.Send(args[1..]);
        ApplicationConfiguration.Initialize();
        if(args.Contains("--preview-motion"))return CommandBar.PreviewMotion();
        if(args.Contains("--verify-focus"))return CommandBar.VerifyFocus();
        if(args.Contains("--verify-pin"))return CommandBar.VerifyPin();
        if(args.Contains("--live-check"))return CommandBar.LiveCheck();
        if (args.Contains("--verify")) return NativeCheck.Run(args.Contains("--dialog"),args.Contains("--voice"));
        if (args.Contains("--verify-home")) return WorkspaceHome.Verify();
        bool shelf=args.Contains("--shelf"), chat=args.Contains("--chat");
        using var showShelf=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\EIKO.Native.Shelf");
        using var showChat=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\EIKO.Native.Chat");
        bool home = shelf || chat || args.Contains("--home") || (WorkspacePaths.IsIntegrated && !args.Contains("--hidden"));
        using var showHome = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\EIKO.Native.Home");
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\EIKO.Native.Show", out bool first);
        if (!first) { (shelf ? showShelf : chat ? showChat : home ? showHome : signal).Set(); return 0; }
        using var window = new CommandBar();
        using var timer = new Timer { Interval = 250 };
        timer.Tick += (_, _) => {
            if(showShelf.WaitOne(0))window.ShowHome("shelf");
            else if(showChat.WaitOne(0))window.ShowHome("chat");
            else if(showHome.WaitOne(0))window.ShowHome();
            else if(signal.WaitOne(0))window.Reveal();
        };
        timer.Start();
        _ = window.Handle;
        using var pipe=new DesktopControl(window);
        if (home) window.ShowHome(shelf?"shelf":chat?"chat":WorkspacePaths.HasResearch?"start":"bench");
        else
        {
            if (!args.Contains("--hidden")) window.Show();
            window.BeginInvoke(window.Connect);
        }
        Application.Run();
        return 0;
    }

}

/// <summary>Native topmost bar. No browser engine, global input synthesis or UI automation.</summary>
internal sealed partial class CommandBar : Form
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr handle,int id,int modifiers,int key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr handle,int id);
    private const int Hotkey=0x0312, Toggle=1, ControlOnce=0x4006;
    private readonly NotifyIcon tray = new() { Text = "EIKO · 原生助手" };
    private readonly CancellationTokenSource lifetime = new();
    private bool available, connecting, quitting, registered;
    private readonly bool preview;
    private readonly Timer retryKey = new() { Interval=5000 };

    internal CommandBar(bool previewOnly=false,bool playRecording=false)
    {
        replaying=playRecording;
        preview=previewOnly;
        Text="EIKO · 原生助手";
        FormBorderStyle=FormBorderStyle.None;
        ShowInTaskbar=true;
        TopMost=true;
        MinimizeBox=false;
        StartPosition=FormStartPosition.Manual;
        Icon=tray.Icon=StartupCover.LoadIcon();
        DoubleBuffered=true;
        BuildLayout();
        BindPin();
        var area=Screen.PrimaryScreen!.WorkingArea;
        Location=new Point(area.Left+(area.Width-Width)/2,area.Top+area.Height/12);
        if (!preview) SetupTray();
        BindOutsideFocus();
        Shown+=(_,_)=>{
            if(!preview)BeginInvoke(()=>{
                if(GetForegroundWindow()!=Handle)FoldOnBlur();
            });
        };
        settings.Closed+=(_,_)=>{
            if(!quitting && IsHandleCreated) BeginInvoke(()=>{
                if(!ContainsFocus && GetForegroundWindow()!=Handle)FoldOnBlur();
            });
        };
        FormClosing+=(_,args)=>{ if (!quitting && args.CloseReason==CloseReason.UserClosing){args.Cancel=true; Hide();} };
    }

    private WorkspaceHome? workspace;

    internal void ShowHome(string? page=null)
    {
        if (quitting || preview) return;
        if (workspace is null || workspace.IsDisposed)
            workspace = new WorkspaceHome(Reveal, Quit,initial:page??"start");
        else if(page!=null)workspace.SelectPage(page);
        workspace.Present();
    }

    private void SetupTray()
    {
        var menu=new ContextMenuStrip();
        menu.Items.Add("EIKO 工作台",null,(_,_)=>ShowHome());
        var toggle=menu.Items.Add("显示命令条",null,(_,_)=>Reveal());
        menu.Items.Add("停止当前操作",null,(_,_)=>StopAction());
        menu.Items.Add("结束通话",null,(_,_)=>EndCall("已断开"));
        menu.Items.Add("退出 EIKO 原生版",null,(_,_)=>Quit());
        tray.ContextMenuStrip=menu;
        tray.BalloonTipClicked+=(_,_)=>Reveal();
        tray.MouseClick+=(_,args)=>{if(args.Button==MouseButtons.Left) Reveal();};
        tray.Visible=true;
        void Bind()
        {
            if (!registered) registered=RegisterHotKey(Handle,Toggle,ControlOnce,(int)Keys.Space);
            toggle.Text=registered?"显示命令条    Ctrl+Shift+Space":"显示命令条（快捷键被占用）";
            // Keep the low-frequency style check active without raising a healthy window.
        }
        retryKey.Tick+=(_,_)=>Bind();
        retryKey.Start();
        Bind();
    }

    protected override void WndProc(ref Message message)
    {
        if(InterceptMinimize(ref message))return;
        if(message.Msg==Hotkey && message.WParam==Toggle)
        {
            if(Visible && ContainsFocus && composing && !approval)FoldOnBlur();else Reveal();
            return;
        }
        base.WndProc(ref message);
        if(message.Msg==PositionChanged)QueuePin();
    }

    protected override bool ProcessCmdKey(ref Message message, Keys key)
    {
        if(key==(Keys.Control|Keys.Oemcomma)){
            settings.Show(this,new Point(rim.Left,rim.Bottom));return true;
        }
        if(key==(Keys.Control|Keys.M)){ToggleMic();return true;}
        if(key==(Keys.Control|Keys.H)){ShowHistory();return true;}
        if(key==Keys.Escape && Speaking && !approval && !composing){InterruptSpeech();return true;}
        if(key!=Keys.Escape) return base.ProcessCmdKey(ref message,key);
        if(motion.Enabled){if(opening)FoldOnBlur();return true;}
        if(composing && prompt.TextLength>0)prompt.Clear();
        else if(approval) StopAction();
        else if(composing) FoldOnBlur();
        else if(Active) StopAction();
        else FoldOnBlur();
        return true;
    }

    protected override bool ShowWithoutActivation => true;

    internal void Reveal()
    {
        if (preview) return;
        Show();
        Connect();
        RestorePin();
        Activate();
        OpenComposer();
    }

    internal async void Connect()
    {
        if (connecting || available || quitting) return;
        connecting=true;
        try
        {
            await LocalServices.EnsureReady(false,lifetime.Token,Status);
            if (quitting) return;
            available=true;
            Status("就绪");
            if(queued.Length>0 || microphone) StartCall();
        }
        catch(Exception error) when (!quitting) { ReportConnectionFailure(error); }
        catch(OperationCanceledException) when (quitting) { }
        finally { connecting=false; }
    }

    /// <summary>Release pending controls and return an unsent command to the editor.</summary>
    private void ReportConnectionFailure(Exception error)
    {
        available=microphone=reopen=false;
        actionTitle="";
        if(queued.Length>0 && prompt.TextLength==0){
            prompt.Text=queued;
            queued="";
        }
        Status("连接失败 · 右键重新连接");
        ShowAnswer($"连接失败（{error.HResult:X8}） {error.Message}。右键可重新连接。");
    }

    private void Quit()
    {
        quitting=true;
        EndCall("");
        tray.Visible=false;
        Close();
        Application.ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing && !IsDisposed)
        {
            quitting=true;
            workspace?.Dispose();
            lifetime.Cancel();
            if(registered) UnregisterHotKey(Handle,Toggle);
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
            retryKey.Dispose();
            focusWatch.Dispose();
            pulse.Dispose();
            paintClock.Dispose();
            renderer.Dispose();
            motion.Dispose();

            audio?.Dispose();
            session?.Dispose();
            picture.Image?.Dispose();

            vision.Dispose();
            settings.Dispose();
            hints.Dispose();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
