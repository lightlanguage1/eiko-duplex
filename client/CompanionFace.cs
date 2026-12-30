using System.Drawing.Drawing2D;
using static System.MathF;

internal static partial class GlassOrb
{
    private const float DesignSide=56, BlinkPeriod=4.75f, BlinkHalfWidth=.115f;

    /// <summary>Vector face in local coordinates. Fixed drawing cost apart from rasterization.</summary>
    private static void DrawCompanion(Bitmap frame,float reveal,Motion motion)
    {
        if(reveal<=0)return;
        using var canvas=Graphics.FromImage(frame);
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        canvas.PixelOffsetMode=PixelOffsetMode.HighQuality;
        canvas.TranslateTransform(frame.Width*.5f,frame.Height*.5f);
        float scale=Min(frame.Width,frame.Height)*(.72f+.28f*reveal)/DesignSide;
        canvas.ScaleTransform(scale,scale);
        int alpha=(int)Round(255*reveal);
        PaintVisor(canvas,alpha);
        PaintEyes(canvas,alpha,motion);
        PaintSpark(canvas,alpha,motion);
    }

    /// <summary>Recessed midnight lens with a reflected lower lip.</summary>
    private static void PaintVisor(Graphics canvas,int alpha)
    {
        using var lens=BarButton.Round(new Rectangle(-19,-11,38,24),12);
        using var shade=new LinearGradientBrush(new Point(0,-12),new Point(0,14),
            Color.FromArgb(alpha,31,43,88),Color.FromArgb(alpha,6,13,42));
        using var edge=new Pen(Color.FromArgb(alpha*3/4,224,255,255),1.35f);
        canvas.FillPath(shade,lens);
        canvas.DrawPath(edge,lens);
    }

    /// <summary>Slow gaze and blink with activity-dependent vertical movement.</summary>
    private static void PaintEyes(Graphics canvas,int alpha,Motion motion)
    {
        float blink=SmoothStep(Abs(motion.Drift%BlinkPeriod-3.1f)/BlinkHalfWidth);
        float height=blink*(2.65f+1.55f*motion.Charge);
        float gaze=1.25f*Sin(motion.Drift*1.24f);
        using var light=new Pen(Color.FromArgb(alpha,116,255,227),4.6f){
            StartCap=LineCap.Round,EndCap=LineCap.Round};
        for(int i=-1;i<=1;i+=2){
            float center=gaze+7.3f*i;
            canvas.DrawLine(light,center,1-height,center,1+height+.01f);
        }
    }

    /// <summary>One warm, four-point signal light on the upper right corner.</summary>
    private static void PaintSpark(Graphics canvas,int alpha,Motion motion)
    {
        canvas.TranslateTransform(16,-15);
        float scale=1+.07f*Sin(motion.Drift*2.8f)+.09f*motion.Charge;
        canvas.ScaleTransform(scale,scale);
        using var star=new GraphicsPath();
        star.AddBezier(0,-9,1.7f,-2.6f,2.6f,-1.7f,8,0);
        star.AddBezier(8,0,2.6f,1.7f,1.7f,2.6f,0,9);
        star.AddBezier(0,9,-1.7f,2.6f,-2.6f,1.7f,-8,0);
        star.AddBezier(-8,0,-2.6f,-1.7f,-1.7f,-2.6f,0,-9);
        star.CloseFigure();
        using var light=new LinearGradientBrush(new Point(0,-9),new Point(0,9),
            Color.FromArgb(alpha,255,249,166),Color.FromArgb(alpha,255,140,58));
        using var edge=new Pen(Color.FromArgb(alpha,255,255,244),1.4f){LineJoin=LineJoin.Round};
        canvas.FillPath(light,star);
        canvas.DrawPath(edge,star);
    }
}
