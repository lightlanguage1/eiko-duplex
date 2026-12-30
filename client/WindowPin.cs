using System.Runtime.InteropServices;
using System.ComponentModel;

internal sealed partial class CommandBar
{
    private const int ExtendedStyle = -20, PinnedStyle = 8;
    private const int SystemCommand = 0x112, MinimizeCommand = 0xF020;
    private const int PositionChanged = 0x47, ShowNormalWithoutActivation = 4;
    private const uint KeepBoundsAndFocus = 0x1 | 0x2 | 0x10 | 0x200;
    private static readonly nint TopBand = -1;
    private bool pinPending, restoring;

    [DllImport("user32.dll",SetLastError=true)]
    private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")]
    private static extern int ReadStyle(nint hwnd,int field);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd,int command);
    private bool Pinned => IsHandleCreated && (ReadStyle(Handle,ExtendedStyle)&PinnedStyle)!=0;

    /// <summary>Defer until Windows finishes the focus change. No activation or focus request.</summary>
    private void QueuePin(bool raise=false)
    {
        if(quitting || restoring || !Visible || !IsHandleCreated || IsDisposed)return;
        if(pinPending || (!raise && Pinned && !IsIconic(Handle)))return;
        pinPending=true;
        BeginInvoke(()=>{pinPending=false; RestorePin();});
    }

    private void RestorePin()
    {
        if(quitting || restoring || !Visible || !IsHandleCreated || settings.Visible)return;
        restoring=true;
        try {
            if(IsIconic(Handle))ShowWindow(Handle,ShowNormalWithoutActivation);
            if(!SetWindowPos(Handle,TopBand,0,0,0,0,KeepBoundsAndFocus))
                System.Diagnostics.Trace.TraceWarning(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        } finally {restoring=false;}
    }

    private void BindPin()
    {
        VisibleChanged+=(_,_)=>QueuePin(true);
        Deactivate+=(_,_)=>QueuePin(true);
        settings.Closed+=(_,_)=>QueuePin(true);
        Resize+=(_,_)=>QueuePin();
        retryKey.Tick+=(_,_)=>QueuePin();
    }

    private bool InterceptMinimize(ref Message message)
    {
        if(message.Msg!=SystemCommand || (message.WParam.ToInt64()&0xfff0)!=MinimizeCommand)return false;
        if(!approval)FoldOnBlur();
        QueuePin(true);
        message.Result=0;
        return true;
    }
}
