using System.Drawing.Drawing2D;

/// <summary>Interactive analytical cosine of two unit vectors, unrelated to model measurements. O(1).</summary>
internal sealed class CosineDiagram:Panel
{
    private const int SliderHeight=30;
    private int degrees=60;
    private bool over;
    private static readonly Color Accent=Color.FromArgb(255,97,61);
    private static readonly Color Ink=Color.FromArgb(244,241,235);

    internal CosineDiagram()
    {
        ResizeRedraw=true;DoubleBuffered=true;BackColor=Color.FromArgb(16,17,19);
        SetStyle(ControlStyles.Selectable,true);
        TabStop=true;
        MouseEnter+=(_,_)=>{over=true;Invalidate();};
        MouseLeave+=(_,_)=>{over=false;Invalidate();};
        Cursor=Cursors.Hand;
        MouseDown+=(_,args)=>{Focus();SetDirection(args.X,args.Y);};
        MouseMove+=(_,args)=>{if(args.Button==MouseButtons.Left)SetDirection(args.X,args.Y);};
    }

    private PointF Origin=>new(Width/2f,Height-SliderHeight-25f);

    protected override bool IsInputKey(Keys keyData)=>keyData is Keys.Left or Keys.Right||base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if(args.KeyCode is not (Keys.Left or Keys.Right))return;
        degrees=Math.Clamp(degrees+(args.KeyCode==Keys.Left?-1:1),0,180);
        Invalidate();
    }

    private void SetDirection(int x,int y)
    {
        if(y<22||Width<160)return;
        if(y>=Height-SliderHeight)degrees=(int)Math.Clamp(Math.Round(180d*(x-10)/(Width-20)),0,180);
        else{
            double radians=Math.Atan2(Math.Max(0,Origin.Y-y),x-Origin.X);
            degrees=(int)Math.Round(radians*180/Math.PI);
        }
        Invalidate();
    }

    internal void CheckInteraction()
    {
        if(Width<160)throw new IOException("向量示例宽度不足");
        SetDirection(Width/2,Height-10);
        if(Math.Abs(degrees-90)>1)throw new IOException("向量角度映射异常");
        SetDirection(Width-10,Height-10);
        if(degrees!=180)throw new IOException("向量边界映射异常");
        SetDirection(10+(Width-20)/3,Height-10);
    }

    private void DrawSlider(Graphics canvas)
    {
        int middle=Height-SliderHeight/2;
        int handle=10+(Width-20)*degrees/180;
        using var rail=new Pen(Color.FromArgb(63,63,70),4);
        using var fill=new Pen(Accent,4);
        using var handleBrush=new SolidBrush(Ink);
        canvas.DrawLine(rail,10,middle,Width-10,middle);
        canvas.DrawLine(fill,10,middle,handle,middle);
        if(over||Focused){
            using var halo=new SolidBrush(Color.FromArgb(65,Accent));
            canvas.FillEllipse(halo,handle-10,middle-10,20,20);
        }
        canvas.FillEllipse(handleBrush,handle-6,middle-6,12,12);
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        if(Width<160||Origin.Y<60)return;
        var canvas=args.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        DrawSlider(canvas);
        int angle=degrees;
        double radians=angle*Math.PI/180;
        float cosine=(float)Math.Cos(radians),sine=(float)Math.Sin(radians);
        float radius=Math.Min(Width*.4f,Origin.Y-35);
        var tip=new PointF(Origin.X+radius*cosine,Origin.Y-radius*sine);
        using var guide=new Pen(Color.FromArgb(85,85,89)){DashStyle=DashStyle.Dot};
        canvas.DrawArc(guide,Origin.X-radius,Origin.Y-radius,radius*2,radius*2,180,180);
        canvas.DrawLine(guide,tip.X,tip.Y,tip.X,Origin.Y);
        canvas.DrawLine(guide,Origin.X-radius,Origin.Y,Origin.X,Origin.Y);
        using var key=new Pen(Ink,2.3f){EndCap=LineCap.ArrowAnchor};
        using var query=new Pen(Accent,2.3f){EndCap=LineCap.ArrowAnchor};
        canvas.DrawLine(key,Origin.X,Origin.Y,Origin.X+radius,Origin.Y);
        canvas.DrawLine(query,Origin,tip);
        canvas.DrawArc(query,Origin.X-22,Origin.Y-22,44,44,-angle,angle);
        TextRenderer.DrawText(canvas,"向量夹角    "+angle+"°",Font,Point.Empty,Ink);
        TextRenderer.DrawText(canvas,$"相似度   {cosine:F2}",Font,new Rectangle(0,0,Width,24),Accent,TextFormatFlags.Right);
        TextRenderer.DrawText(canvas,"单位向量示例 · 拖动调节",Font,new Rectangle(0,(int)Origin.Y+3,Width,22),
            Color.FromArgb(170,169,175),TextFormatFlags.HorizontalCenter);
    }
}
