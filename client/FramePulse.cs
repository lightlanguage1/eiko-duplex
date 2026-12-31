using System.Diagnostics;

/// <summary>Only active, visible surfaces tick. Collect paint completions independently from timer events.</summary>
internal sealed class FramePulse:IDisposable
{
    private const int SampleCount=180;
    private readonly VoiceRefresh clock;
    private readonly DesktopPulse desktop;
    private readonly long[] stamps=new long[SampleCount];
    private long lastTick;
    private int cursor,count;
    internal bool Running=>clock.Running;
    internal void SetVisibleRoute(bool visible)
    {
        clock.SetVisibleRoute(visible);
        if(!visible)Reset();
    }
    internal FramePulse(Control target,Action<float> advance)
    {
        clock=new VoiceRefresh(target,()=>{},1000);
        desktop=new(target,()=>Tick(advance));
        clock.VisibilityChanged+=desktop.SetActive;
        desktop.SetActive(clock.Running);
        target.VisibleChanged+=(_,_)=>Reset();
        target.Disposed+=(_,_)=>Dispose();
    }

    private void Tick(Action<float> advance)
    {
        long now=Stopwatch.GetTimestamp();
        float seconds=lastTick==0?1/60f:(float)Stopwatch.GetElapsedTime(lastTick,now).TotalSeconds;
        lastTick=now;
        advance(Math.Clamp(seconds,.001f,.08f));
    }

    internal void Reset(){count=cursor=0;lastTick=0;}
    internal void Painted()
    {
        long now=Stopwatch.GetTimestamp();
        if(count>0&&Stopwatch.GetElapsedTime(stamps[(cursor+SampleCount-1)%SampleCount],now).TotalSeconds>.5)count=0;
        stamps[cursor]=now;
        cursor=(cursor+1)%SampleCount;
        count=Math.Min(count+1,SampleCount);
    }

    internal (int frames,double fps,double p95ms) Sample()
    {
        if(!Running||count<3)return (0,0,0);
        int start=(cursor+SampleCount-count)%SampleCount;
        var times=new double[count-1];
        for(int i=0;i<times.Length;i++)
            times[i]=Stopwatch.GetElapsedTime(stamps[(start+i)%SampleCount],stamps[(start+i+1)%SampleCount]).TotalMilliseconds;
        Array.Sort(times);
        return (count,Math.Round(1000/Math.Max(.01,times.Average()),1),Math.Round(times[(int)(.95*times.Length)],1));
    }

    internal object Snapshot()
    {
        var (frames,fps,p95ms)=Sample();
        return new{running=Running,frames,fps,p95ms};
    }
    public void Dispose(){clock.Dispose();desktop.Dispose();}
}

/// <summary>Wait for composition off-thread. At most one frame in flight, O(1) space.</summary>
internal sealed class DesktopPulse:IDisposable
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
    private readonly ManualResetEvent active=new(false);
    private readonly Control surface;
    private readonly Action advance;
    private volatile bool closed,visible;
    private int queued;

    internal DesktopPulse(Control surface,Action advance)
    {
        this.surface=surface;
        this.advance=advance;
        new Thread(Pump){Name="EIKO presentation",IsBackground=true}.Start();
    }

    internal void SetActive(bool enabled)
    {
        if(closed)return;
        visible=enabled;
        if(enabled)active.Set();
        else active.Reset();
    }

    private void Pump()
    {
        long previous=0;
        while(active.WaitOne()){
            if(closed)break;
            long start=Stopwatch.GetTimestamp();
            if(DwmFlush()!=0||Stopwatch.GetElapsedTime(start).TotalMilliseconds<1)Thread.Sleep(12);
            if(!visible||Stopwatch.GetElapsedTime(previous).TotalMilliseconds<7)continue;
            if(Interlocked.Exchange(ref queued,1)!=0)continue;
            previous=Stopwatch.GetTimestamp();
            try{surface.BeginInvoke(Render);}
            catch(InvalidOperationException){Interlocked.Exchange(ref queued,0);}
        }
        lock(active)active.Dispose();
    }

    private void Render()
    {
        try{
            if(!visible||closed||!surface.IsHandleCreated)return;
            advance();
            surface.Update();
        }finally{Interlocked.Exchange(ref queued,0);}
    }

    public void Dispose()
    {
        if(closed)return;
        visible=false;
        lock(active){closed=true;active.Set();}
    }
}
