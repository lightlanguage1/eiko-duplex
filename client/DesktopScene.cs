using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Diagnostics;

internal sealed partial class CommandBar
{
    private const int NoRedirection=0x00200000;
    private readonly SceneRenderer renderer=new();
    private readonly System.Windows.Forms.Timer paintClock=new(){Interval=16};
    private bool nativeFailed,painting,dirty=true;
    private const int IdleFrameMs=30, CaretBlinkMs=500;
    private long speechEnd,thoughtEnd,lastFrame;
    private float energy;
    private int Edge=>Units(9);
    private bool Pending => microphone && !ready;
    private string OrbMode => IdleOrb?"idle":running.Count>0?"working":Speaking?"speaking":
        thoughtEnd>Environment.TickCount64 || actionTitle.Length>0?"thinking":"listening";
    private bool Speaking=>Environment.TickCount64<speechEnd || audio?.IsPlaying==true;

    protected override CreateParams CreateParams {
        get {
            var options=base.CreateParams;
            options.ExStyle|=PinnedStyle;
            if(!nativeFailed && (!preview || replaying))options.ExStyle|=NoRedirection;
            return options;
        }
    }

    protected override void OnHandleCreated(EventArgs args)
    {
        base.OnHandleCreated(args);
        pinPending=false;
        QueuePin(true);
        if(!nativeFailed && (!preview || replaying) && !renderer.Attach(Handle))BeginInvoke(FallbackSurface);
    }

    protected override void OnHandleDestroyed(EventArgs args)
    {
        if(registered){UnregisterHotKey(Handle,Toggle);registered=false;}
        renderer.Dispose();
        base.OnHandleDestroyed(args);
    }

    private void FallbackSurface()
    {
        if(nativeFailed || quitting || IsDisposed)return;
        nativeFailed=true;
        RecreateHandle();
        TransparencyKey=BackColor=Color.FromArgb(1,2,3);
        mark.BackColor=BackColor;
        ResizeBar();
    }

    private void InitScene()
    {
        paintClock.Tick+=(_,_)=>RenderDesktop();
        VisibleChanged+=(_,_)=>{paintClock.Enabled=Visible;dirty=true;};
        foreach(Control control in Controls)
            control.Invalidated+=(_,_)=>{if(!painting)dirty=true;};
        Invalidated+=(_,_)=>dirty=true;
        prompt.MouseUp+=(_,_)=>dirty=true;
        prompt.KeyUp+=(_,_)=>dirty=true;
        answer.VScroll+=(_,_)=>dirty=true;
    }

    private void RenderDesktop()
    {
        if(!Visible || painting || quitting || !renderer.Active || Width<=0 || Height<=0)return;
        long now=Environment.TickCount64;
        bool animating=Glowing || Working || motion.Enabled || Pending || (microphone && composing);
        if(!dirty && !animating && IdleOrb && now-lastFrame<IdleFrameMs)return;
        if(!dirty && !animating && !ShowOrb
            && (!prompt.Focused || now/CaretBlinkMs==lastFrame/CaretBlinkMs))return;
        painting=true;
        try{
            lastFrame=now;
            renderer.Render(ClientSize,PaintFrame);
            if(!renderer.Present())BeginInvoke(FallbackSurface);
            dirty=false;
        }finally{painting=false;}
    }

    private void PaintFrame(Graphics canvas)
    {
        if(motion.Enabled){PaintMotion(canvas);return;}
        if(!rim.IsEmpty)PaintCapsule(canvas,rim,composing && !microphone && prompt.Focused);
        if(!mini.IsEmpty)PaintCapsule(canvas,mini,false);
        if(!card.IsEmpty)PaintCapsule(canvas,card,false);
        if(mark.Visible)PaintOrb(canvas);
        foreach(Control element in Controls){
            if(element.Visible && element!=mark && element!=closeVoice)DrawControl(canvas,element);
        }
        if(closeVoice.Visible)PaintClose(canvas);
        DrawSubmission(canvas);
        if(prompt.Visible)PaintCaret(canvas);
    }

    private void PaintOrb(Graphics canvas)
    {
        string mode=OrbMode;
        if(state.Text!=PillText())state.Text=PillText();
        AdvanceLight(mode);
        GlassOrb.Draw(canvas,mark.Bounds,Phase,energy,mode,pigment);
        if(unreadReply && !expanded){
            var dot=new Rectangle(mark.Right-Units(13),mark.Top+Units(5),Units(8),Units(8));
            canvas.FillEllipse(Brushes.DodgerBlue,dot);
            canvas.DrawEllipse(Pens.White,dot);
        }
    }

    private void DrawControl(Graphics canvas,Control element)
    {
        if(element.Width==0 || element.Height==0)return;
        if(Working && (element==progress || element==state)){PaintWorkingTitle(canvas,element);return;}
        if(element==go && Pending){PaintSpinner(canvas,go.Bounds);return;}
        if(element==prompt && cue.Visible){
            TextRenderer.DrawText(canvas,cue.Text,prompt.Font,prompt.Bounds,Muted,Paper,
                TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter);
            return;
        }
        // The native edit buffer keeps IME, selection, accessibility and caret coordinates.
        using var pixels=new Bitmap(element.Width,element.Height,PixelFormat.Format24bppRgb);
        element.DrawToBitmap(pixels,new Rectangle(Point.Empty,element.Size));
        canvas.DrawImageUnscaled(pixels,element.Location);
    }

    private void PaintCaret(Graphics canvas)
    {
        if(!prompt.Focused || prompt.SelectionLength!=0 || lastFrame/CaretBlinkMs%2!=0)return;
        Point point=prompt.GetPositionFromCharIndex(prompt.SelectionStart);
        point.Offset(prompt.Location);
        if(prompt.Bounds.Contains(point))canvas.DrawLine(Pens.Black,point.X,point.Y,point.X,point.Y+prompt.Font.Height);
    }

    private void PaintSpinner(Graphics canvas,Rectangle bounds)
    {
        int side=Units(12);
        bounds=new Rectangle(bounds.Left+(bounds.Width-side)/2,bounds.Top+(bounds.Height-side)/2,side,side);
        using var track=new Pen(Line,side/9.6f);
        using var ink=new Pen(Ink,side/9.6f){StartCap=LineCap.Round,EndCap=LineCap.Round};
        canvas.DrawEllipse(track,bounds);
        canvas.DrawArc(ink,bounds,(Environment.TickCount64%1000)*.36f,270);
    }

    private void PaintClose(Graphics canvas)
    {
        var box=closeVoice.Bounds;
        using var fill=new SolidBrush(Paper);
        canvas.FillEllipse(fill,box);
        canvas.DrawEllipse(Pens.LightGray,box);
        box.Inflate(-box.Width/3,-box.Height/3);
        canvas.DrawLine(Pens.DimGray,box.Left,box.Top,box.Right,box.Bottom);
        canvas.DrawLine(Pens.DimGray,box.Right,box.Top,box.Left,box.Bottom);
    }
}
