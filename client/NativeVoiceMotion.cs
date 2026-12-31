/// <summary>User-visible route only. Stop sampling while hidden, minimized or unmounted.</summary>
internal sealed class VoiceRefresh:IDisposable
{
    private readonly System.Windows.Forms.Timer timer=new();
    private readonly Control page;
    private readonly Action update;
    private Form? window;
    private bool suspended;
    internal event Action<bool>? VisibilityChanged;

    internal VoiceRefresh(Control page,Action update,int interval)
    {
        this.page=page;
        this.update=update;
        timer.Interval=interval;
        timer.Tick+=(_,_)=>{if(CanRefresh)update();else timer.Stop();};
        page.HandleCreated+=Attach;
        page.HandleDestroyed+=Detach;
        page.VisibleChanged+=Sync;
        if(page.IsHandleCreated)Attach(null,EventArgs.Empty);
    }

    private bool CanRefresh=>!suspended&&page.Visible&&page.IsHandleCreated&&!page.IsDisposed&&
        window is {IsDisposed:false,Visible:true}&&window.WindowState!=FormWindowState.Minimized;
    internal bool Running=>timer.Enabled;
    internal void SetVisibleRoute(bool visible)
    {
        suspended=!visible;
        Sync(null,EventArgs.Empty);
    }
    internal void SetInterval(int milliseconds){if(timer.Interval!=milliseconds)timer.Interval=milliseconds;}

    private void Attach(object? sender,EventArgs args)
    {
        Detach(null,EventArgs.Empty);
        window=page.FindForm();
        if(window==null)return;
        window.Resize+=Sync;
        window.VisibleChanged+=Sync;
        Sync(sender,args);
    }

    private void Sync(object? sender,EventArgs args)
    {
        bool visible=CanRefresh;
        if(timer.Enabled==visible)return;
        timer.Enabled=visible;
        VisibilityChanged?.Invoke(visible);
        if(visible)update();
    }

    private void Detach(object? sender,EventArgs args)
    {
        timer.Stop();
        VisibilityChanged?.Invoke(false);
        if(window==null)return;
        window.Resize-=Sync;
        window.VisibleChanged-=Sync;
        window=null;
    }

    public void Dispose()
    {
        page.HandleCreated-=Attach;
        page.HandleDestroyed-=Detach;
        page.VisibleChanged-=Sync;
        Detach(null,EventArgs.Empty);
        timer.Dispose();
    }
}

/// <summary>Animate visual changes only. Native Button retains command, keyboard and accessibility behaviour.</summary>
internal abstract class VoiceActionButton:Button
{
    private const int TransitionMs=136;
    private readonly StudioMotion hoverMotion,selectionMotion;
    private bool over,down,selected;
    protected float HoverProgress=>hoverMotion.Value;
    protected float SelectionProgress=>selectionMotion.Value;
    protected bool Pressed=>Enabled&&down;
    protected bool Highlighted=>selected;

    protected VoiceActionButton()
    {
        hoverMotion=new StudioMotion(this,_=>Invalidate());
        selectionMotion=new StudioMotion(this,_=>Invalidate());
        MouseEnter+=(_,_)=>SetHover(true);
        MouseLeave+=(_,_)=>SetHover(false);
        MouseDown+=(_,args)=>{if(args.Button==MouseButtons.Left)SetDown(true);};
        MouseUp+=(_,_)=>SetDown(false);
        MouseCaptureChanged+=(_,_)=>{if(!Capture)SetDown(false);};
        KeyDown+=(_,args)=>{if(args.KeyCode==Keys.Space)SetDown(true);};
        KeyUp+=(_,_)=>SetDown(false);
        LostFocus+=(_,_)=>SetDown(false);
        VisibleChanged+=(_,_)=>ResetState();
        EnabledChanged+=(_,_)=>ResetState();
        HandleDestroyed+=(_,_)=>{hoverMotion.Cancel();selectionMotion.Cancel();};
    }

    private void ResetState()
    {
        over=down=false;
        selectionMotion.Set(Enabled&&selected?1:0);
        hoverMotion.Set(0);
    }

    protected void SetSelected(bool value)
    {
        if(selected==value)return;
        selected=value;
        selectionMotion.Go(Enabled&&selected?1:0,Duration);
    }

    private void SetHover(bool value)
    {
        if(over==value)return;
        over=value;
        if(!over)SetDown(false);
        hoverMotion.Go(Enabled&&over?1:0,Duration);
    }

    private void SetDown(bool value)
    {
        if(down==value)return;
        down=value;
        Invalidate();
    }

    private int Duration=>Enabled&&Visible&&IsHandleCreated?TransitionMs:0;

    protected static Color Mix(Color first,Color second,float progress)=>StudioMotion.Mix(first,second,progress);

    // UI-only acceptance. Never dispatch a mouse, keyboard or hardware event.
    internal async Task CheckFeedbackAsync()
    {
        if(!Enabled||!Visible||!IsHandleCreated)throw new InvalidOperationException("按钮未呈现");
        SetHover(true);
        for(int i=0;i<32&&hoverMotion.Running;i++)await Task.Delay(16);
        if(HoverProgress<.9f)throw new InvalidOperationException("悬停过渡未完成");
        SetDown(true);
        if(!Pressed)throw new InvalidOperationException("缺少按下反馈");
        SetDown(false);
        SetHover(false);
        ResetState();
    }
}
