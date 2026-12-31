using System.Drawing.Drawing2D;

/// <summary>Oscillating wire torus. Envelope follows the actual mic / playback peaks. O(lines × samples).</summary>
internal sealed class VoiceField:Control
{
    private const int Filaments=44, Samples=108;
    private readonly PointF[] strand=new PointF[Samples+1];
    private const int Specks=12;
    private readonly RectangleF[] embers=new RectangleF[Filaments*Specks];
    private readonly RectangleF[] highlights=new RectangleF[Filaments*2];
    private readonly RectangleF[] coronas=new RectangleF[Filaments*2];
    private float level,phase;
    internal readonly FramePulse Pulse;
    private float peakLevel,magnet,leanX,leanY,goalX,goalY;
    private bool inside;
    private float waveAge=2,waveX,waveY;
    private float rotation;
    internal float WaveAge=>waveAge;
    internal float Attraction=>magnet;
    private readonly float[] attraction=new float[Samples];
    private readonly float[] axis=new float[Samples], thickness=new float[Samples], elevation=new float[Samples];
    private readonly float[] cosine=new float[Samples], sine=new float[Samples];
    private readonly float[] radial=new float[Samples], offset=new float[Samples];
    private bool speaking,active;
    internal VoiceField()
    {
        ResizeRedraw=DoubleBuffered=true;
        BackColor=NativeVoice.Night;
        AccessibleName="语音动态声环";
        Pulse=new(this,Advance);
        MouseMove+=(_,e)=>PointAt(e.Location);
        MouseLeave+=(_,_)=>PointAt(null);
        MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left)Ripple(e.Location);};
        AccessibleDescription="移动时声环跟随，点击产生涟漪。不会控制麦克风。";
        VisibleChanged+=(_,_)=>{if(!Visible)PointAt(null);};
        for(int j=0;j<Samples;j++){
            float angle=MathF.Tau*j/Samples;
            cosine[j]=MathF.Cos(angle);sine[j]=MathF.Sin(angle);
        }
    }

    internal void UpdateEnergy(float peak,bool open,bool talking)
    {
        active=open;speaking=talking;
        peakLevel=open?Math.Clamp(peak,0,1):0;
    }

    internal void PointAt(Point? position)
    {
        inside=position.HasValue;
        if(position is not {} point)return;
        goalX=Math.Clamp(point.X/(float)Math.Max(1,Width)*2-1,-1,1);
        goalY=Math.Clamp(point.Y/(float)Math.Max(1,Height)*2-.92f,-1,1);
    }

    internal void Ripple(Point position)
    {
        PointAt(position);waveX=goalX;waveY=goalY;waveAge=0;
    }

    private void Advance(float seconds)
    {
        waveAge=Math.Min(2,waveAge+seconds);
        float follow=1-MathF.Exp(-seconds*(inside?10f:5f));
        magnet+=((inside?1:0)-magnet)*follow;
        leanX+=((inside?goalX:0)-leanX)*follow;
        leanY+=((inside?goalY:0)-leanY)*follow;
        level+=(peakLevel-level)*(1-MathF.Exp(-seconds*(peakLevel>level?18f:6f)));
        phase=(phase+seconds*(.63f+.49f*magnet+level*2.2f))%(MathF.Tau*100);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        if(Width<40||Height<40)return;
        var canvas=args.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        float diameter=Math.Min(Width*.92f,Height*.98f)*(1+.03f*magnet);
        canvas.TranslateTransform(Width/2f,Height*.46f);
        canvas.ScaleTransform(diameter/540f,diameter/540f);
        canvas.TranslateTransform(leanX*14,7*MathF.Sin(phase*1.35f)+leanY*11-8*magnet);
        rotation=-21f+5.0f*MathF.Sin(phase*.7f)+leanX*7+leanY*3;
        canvas.RotateTransform(rotation);
        PrepareCurve();
        DrawDepth(canvas);
        canvas.ResetTransform();
        if(active)DrawLevel(canvas);
        Pulse.Painted();
    }

    // Draw the back of the ribbon first. Batch particle passes instead of one GDI call per speck.
    private void DrawDepth(Graphics canvas)
    {
        using var blend=new LinearGradientBrush(new PointF(-233,-140),new PointF(198,175),
            Color.OrangeRed,NativeVoice.Lava);
        blend.InterpolationColors=new ColorBlend{
            Positions=[0,.21f,.38f,.54f,.72f,.86f,1],
            Colors=[Tint(176,47,21),Tint(255,158,88),Tint(255,237,200),Tint(231,64,31),
                Tint(255,107,49),Tint(255,231,198),Tint(196,62,26)]};
        using var wire=new Pen(blend,.83f);
        using var distant=new Pen(Color.FromArgb(80,236,103,59),.72f);
        using var halo=new Pen(Color.FromArgb(active?28:20,255,64,24),7);
        using var bloom=new Pen(Color.FromArgb(12,255,88,33),13);
        int pivot=(int)(phase*Filaments/MathF.Tau)%Filaments;
        for(int i=0;i<Filaments;i++){
            int index=(i+Filaments-pivot)%Filaments;
            MapStrand(index);
            if(index%22==0)canvas.DrawLines(bloom,strand);
            if(index%11==0)canvas.DrawLines(halo,strand);
            canvas.DrawLines(i<Filaments/2?distant:wire,strand);
            SampleSpecks(index);
        }
        using var dust=new SolidBrush(Color.FromArgb(161,255,129,67));
        using var glow=new SolidBrush(Color.FromArgb(42,255,82,24));
        canvas.SmoothingMode=SmoothingMode.None;
        canvas.FillRectangles(dust,embers);
        canvas.FillRectangles(glow,coronas);
        canvas.FillRectangles(Brushes.Bisque,highlights);
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
    }

    private Color Tint(int red,int green,int blue)=>Color.FromArgb((active?179:151)+(int)(48*magnet),red,green,blue);

    private void PrepareCurve()
    {
        var (sin,cos)=MathF.SinCos(rotation*MathF.PI/180);
        for(int j=0;j<Samples;j++){
            float angle=MathF.Tau*j/Samples;
            float pulse=level*(16*MathF.Sin(3*angle+phase)+12*MathF.Cos(6*angle-2*phase));
            float x=cosine[j]*.61f*cos-sine[j]*.42f*sin;
            float y=cosine[j]*.61f*sin+sine[j]*.42f*cos;
            float dx=x-leanX,dy=y-leanY;
            float influence=magnet*MathF.Exp(-6*(dx*dx+dy*dy));
            if(waveAge<1.3f){
                float distance=MathF.Sqrt((x-waveX)*(x-waveX)+(y-waveY)*(y-waveY));
                float front=distance-1.5f*waveAge;
                pulse+=30*MathF.Exp(-2.2f*waveAge-28*front*front)*MathF.Cos(21*front);
            }
            attraction[j]=influence;
            thickness[j]=49+18*MathF.Sin(2*angle+phase)+pulse+12*influence;
            axis[j]=166+21*MathF.Cos(3*angle+phase*.22f)+22*influence;
            elevation[j]=37*MathF.Sin(2*angle+phase*.45f)+14*influence*MathF.Sin(6*angle-phase*3);
            radial[j]=thickness[j]*MathF.Cos(angle+phase);
            offset[j]=thickness[j]*MathF.Sin(angle+phase);
        }
    }

    private void MapStrand(int index)
    {
        var (sin,cos)=MathF.SinCos(index*MathF.Tau/Filaments);
        for(int j=0;j<Samples;j++){
            float radius=axis[j]+radial[j]*cos-offset[j]*sin;
            float y=radius*.68f*sine[j]+elevation[j]+.82f*(offset[j]*cos+radial[j]*sin);
            strand[j]=new PointF(radius*cosine[j],y);
        }
        strand[Samples]=strand[0];
    }

    private void SampleSpecks(int index)
    {
        for(int i=0;i<Specks;i++){
            float position=(index*17+i*13)%Samples+phase*(5+index%4);
            int sample=(int)position%Samples;
            float fraction=position-MathF.Floor(position);
            var point=strand[sample];
            float x=point.X+(strand[sample+1].X-point.X)*fraction;
            float y=point.Y+(strand[sample+1].Y-point.Y)*fraction;
            float size=1.05f+attraction[sample]*1.35f;
            embers[index*Specks+i]=new(x-size/2,y-size/2,size,size);
            if(i>=2)continue;
            float pin=size+.75f;
            highlights[index*2+i]=new(x-pin/2,y-pin/2,pin,pin);
            coronas[index*2+i]=new(x-pin*1.4f,y-pin*1.4f,pin*2.8f,pin*2.8f);
        }
    }

    private void DrawLevel(Graphics canvas)
    {
        using var stroke=new Pen(speaking?Color.AntiqueWhite:NativeVoice.Lava,2.8f)
            {StartCap=LineCap.Round,EndCap=LineCap.Round};
        for(int i=-5;i<=5;i++){
            float intensity=.3f+.7f*Math.Abs(MathF.Cos(phase*8+i*2));
            float height=1+level*intensity*16;
            float center=Height-20;
            float x=Width/2f+i*7;
            canvas.DrawLine(stroke,x,center-height,x,center+height);
        }
    }
}

/// <summary>Keyboard accessible circular voice actions with native hit testing.</summary>
internal sealed class VoiceKey:VoiceActionButton
{
    private readonly string glyph;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Active{get=>Highlighted;set=>SetSelected(value);}
    internal VoiceKey(string kind,string label)
    {
        glyph=kind;AccessibleName=label;
        Cursor=Cursors.Hand;TabStop=true;FlatStyle=FlatStyle.Flat;
        ResizeRedraw=DoubleBuffered=true;
    }


    protected override void OnPaint(PaintEventArgs args)
    {
        if(Width<8||Height<8)return;
        var canvas=args.Graphics;
        canvas.Clear(Parent?.BackColor??NativeVoice.Night);
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        canvas.ScaleTransform(Width/48f,Height/48f);
        float activation=Enabled&&glyph=="send"?1:SelectionProgress;
        Color normal=glyph=="end"?Color.FromArgb(49,31,32):Color.FromArgb(33,34,37);
        Color baseColor=Mix(normal,NativeVoice.Lava,activation);
        var foreground=glyph=="end"?Color.FromArgb(252,130,120):Color.WhiteSmoke;
        var icon=Enabled?Mix(foreground,NativeVoice.Night,activation):Color.FromArgb(114,115,119);
        var edge=Mix(Color.FromArgb(74,73,74),NativeVoice.Lava,HoverProgress);
        if(Pressed){canvas.TranslateTransform(2,2);canvas.ScaleTransform(.915f,.915f);}
        using var fill=new LinearGradientBrush(new Point(0,1),new Point(0,47),
            Mix(baseColor,Color.White,Enabled ? .08f+.15f*HoverProgress:.02f),
            Mix(baseColor,Color.Black,Pressed ? .24f:.09f));
        using var rim=new Pen(Focused&&ShowFocusCues?NativeVoice.Lava:edge,Focused||Pressed?1.5f:.8f);
        using var ink=new Pen(icon,1.85f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        canvas.FillEllipse(fill,1,1,46,46);
        canvas.DrawEllipse(rim,1,1,46,46);
        using var edgeLight=new Pen(Color.FromArgb(Enabled?55:12,255,239,224),.78f);
        canvas.DrawArc(edgeLight,2,2,44,44,216,102);
        DrawGlyph(canvas,ink);
    }

    private void DrawGlyph(Graphics canvas,Pen ink)
    {
        using var brush=new SolidBrush(ink.Color);
        switch(glyph){
            case "mic":
                using(var path=new GraphicsPath()){
                    path.AddRoundedRectangle(new RectangleF(20,13,8,15),new SizeF(4,4));
                    canvas.DrawPath(ink,path);
                }
                canvas.DrawArc(ink,16,16,16,16,0,180);
                canvas.DrawLine(ink,24,32,24,35);
                if(!Active)canvas.DrawLine(ink,14,14,34,34);
                break;
            case "end":
                ink.Width=2.8f;
                canvas.DrawBezier(ink,14,26,16,19,32,19,34,26);
                ink.Width=4.6f;
                canvas.DrawLine(ink,14,26,18,25);
                canvas.DrawLine(ink,30,25,34,26);break;
            case "send":
                canvas.DrawLine(ink,24,14,24,34);
                canvas.DrawLines(ink,new Point[]{new(15,23),new(24,14),new(33,23)});break;
            case "details":canvas.DrawRectangle(ink,13,15,22,15);canvas.DrawLine(ink,20,34,28,34);break;
            case "barge":canvas.FillRectangle(brush,18,16,4,17);canvas.FillRectangle(brush,26,16,4,17);break;
            case "cancel":canvas.FillRectangle(brush,17,17,14,14);break;
            default:for(int i=0;i<3;i++)canvas.FillEllipse(brush,14+8*i,22,4,4);break;
        }
    }
}

internal sealed class VoiceComposer:Panel
{
    internal static readonly Color Surface=Color.FromArgb(21,22,27);
    internal VoiceComposer()
    {
        ResizeRedraw=DoubleBuffered=true;
        BackColor=Surface;
        Enter+=(_,_)=>Invalidate();
        Leave+=(_,_)=>Invalidate();
    }
    protected override void OnPaint(PaintEventArgs args)
    {
        if(Width<20||Height<20)return;
        var canvas=args.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        canvas.Clear(NativeVoice.Night);
        using var shape=new GraphicsPath();
        shape.AddRoundedRectangle(new RectangleF(1,1,Width-3,Height-3),new SizeF(20,20));
        using var tone=new SolidBrush(Surface);
        using var rim=new Pen(ContainsFocus?NativeVoice.Lava:Color.FromArgb(86,85,91));
        canvas.FillPath(tone,shape);canvas.DrawPath(rim,shape);
    }
}
