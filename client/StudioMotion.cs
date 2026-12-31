using System.Diagnostics;
using System.Drawing.Drawing2D;

/// <summary>Share one UI clock between active transitions. No frames or timers retained at rest.</summary>
internal sealed class StudioMotion
{
    private static readonly HashSet<StudioMotion> Active=[];
    private static readonly Lazy<DesktopPulse> Clock=new(MakeClock);
    private readonly Control target;
    private readonly Action<float> update;
    private Action? done;
    private long start;
    private float from,to;
    private int duration;
    internal float Value { get; private set; }
    internal bool Running=>Active.Contains(this);

    internal StudioMotion(Control control,Action<float> apply,float initial=0)
    {
        target=control;update=apply;Value=initial;
        control.Disposed+=(_,_)=>Cancel();
    }

    // One presentation callback for all short transitions, independent of page lifetime.
    private static DesktopPulse MakeClock()
    {
        var dispatcher=new Control{Visible=false};
        _=dispatcher.Handle;
        var pulse=new DesktopPulse(dispatcher,StepAll);
        Application.ThreadExit+=(_,_)=>{pulse.Dispose();dispatcher.Dispose();};
        return pulse;
    }

    private static void StepAll()
    {
        long tick=Stopwatch.GetTimestamp();
        foreach(var transition in Active.ToArray())transition.Step(tick);
        if(Active.Count==0)Clock.Value.SetActive(false);
    }

    internal void Go(float end,int milliseconds,Action? completed=null)
    {
        if(target.IsDisposed||target.Disposing)return;
        if(Running&&to==end&&done==null&&completed==null)return;
        from=Value;to=end;start=Stopwatch.GetTimestamp();done=completed;
        duration=Math.Max(1,milliseconds);
        if(Math.Abs(Value-end)<.001f||milliseconds<1||!SystemInformation.IsMenuAnimationEnabled){
            Finish();return;
        }
        Active.Add(this);
        Clock.Value.SetActive(true);
    }

    internal void Cancel(){Active.Remove(this);done=null;}
    internal void Set(float value){Cancel();Value=value;update(value);}

    private void Step(long now)
    {
        if(target.IsDisposed||target.Disposing){Cancel();return;}
        if(!Running||now<start)return;
        float t=Math.Clamp((float)Stopwatch.GetElapsedTime(start,now).TotalMilliseconds/duration,0,1);
        if(t>=1){Finish();return;}
        float progress=duration<165?1-(1-t)*(1-t)*(1-t):t*t*(3-2*t);
        Value=from+(to-from)*progress;
        update(Value);
    }

    private void Finish()
    {
        var completed=done;Cancel();Value=to;update(Value);completed?.Invoke();
    }

    internal static Color Mix(Color a,Color b,float amount)=>Color.FromArgb(
        (int)MathF.Round(a.R+(b.R-a.R)*amount),
        (int)MathF.Round(a.G+(b.G-a.G)*amount),
        (int)MathF.Round(a.B+(b.B-a.B)*amount));
}

/// <summary>Move the real controls as one native window, preserving selection and scroll offsets.</summary>
internal sealed class SurfaceTransition
{
    private readonly StudioMotion motion;
    private Control? element;
    private int dx,dy;
    internal SurfaceTransition(Control owner)=>motion=new(owner,Apply);
    internal void Enter(Control control,int horizontal=0,int vertical=12)
    {
        Reset();
        if(!control.Visible||control.Parent==null||control.Width<20)return;
        element=control;
        dx=horizontal*control.DeviceDpi/96;dy=vertical*control.DeviceDpi/96;
        control.Dock=DockStyle.None;
        motion.Set(1);motion.Go(0,190,Reset);
    }
    internal void Leave(Control control,Action completed)
    {
        if(element!=control){
            Reset();
            element=control;
            dx=31*control.DeviceDpi/96;dy=0;
            control.Dock=DockStyle.None;
            motion.Set(0);
        }
        motion.Go(1,145,completed);
    }

    private void Apply(float remaining)
    {
        if(element is not {IsDisposed:false,Parent:not null} view)return;
        var bounds=view.Parent.DisplayRectangle;
        int left=bounds.Left+(int)MathF.Round(dx*remaining);
        int top=bounds.Top+(int)MathF.Round(dy*remaining);
        if(view.Left!=left||view.Top!=top||view.Size!=bounds.Size)
            view.SetBounds(left,top,bounds.Width,bounds.Height);
    }
    internal void Reset()
    {
        motion.Cancel();
        if(element is {IsDisposed:false,Parent:not null} view)view.Dock=DockStyle.Fill;
        element=null;
    }
}

/// <summary>One moving accent across adjacent native child windows. Constant work per tab.</summary>
internal sealed class TabGlider
{
    private readonly StudioMotion center;
    private Control? selected;
    private float origin;
    internal TabGlider(Control owner)
    {
        center=new(owner,_=>owner.Invalidate(true));
        owner.SizeChanged+=(_,_)=>center.Set(1);
    }

    private float Position=>origin+(Destination-origin)*center.Value;
    private float Destination=>selected==null?0:selected.Left+selected.Width*.5f;

    internal void Select(Control tab)
    {
        if(selected==tab)return;
        bool snap=selected==null||!tab.Visible;
        origin=Position;
        selected=tab;
        center.Set(snap?1:0);
        if(!snap)center.Go(1,225);
    }

    internal void Draw(Graphics canvas,Control tab)
    {
        if(selected==null)return;
        float progress=center.Value;
        float scale=tab.DeviceDpi/96f;
        float width=scale*(32+21*MathF.Sin(MathF.PI*progress));
        float left=Position-tab.Left-width*.5f;
        if(left>=tab.Width||left+width<0)return;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        using var brush=new SolidBrush(Studio.Orange);
        canvas.FillRoundedRectangle(brush,new RectangleF(left,tab.Height-4*scale,width,3*scale),new SizeF(1.4f*scale,1.4f*scale));
    }
}
