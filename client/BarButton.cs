using System.Drawing.Drawing2D;

/// <summary>Resolution-independent native command buttons. Constant work per paint.</summary>
internal sealed class BarButton : Button
{
    internal string Glyph;
    private readonly float[] levels=new float[4];
    internal void SetLevel(float level)
    {
        Array.Copy(levels,1,levels,0,3);
        levels[3]=Math.Clamp(level*2.2f,0,1);
        if(Visible && Glyph=="wave")Invalidate();
    }

    private void DrawWave(Graphics canvas,Pen ink)
    {
        for(int i=0;i<4;i++){
            float height=2+levels[i]*10;
            canvas.DrawLine(ink,11+i*6,20-height,11+i*6,20+height);
        }
    }
    private bool hovered;
    public BarButton(string glyph,string label)
    {
        Glyph=glyph;
        AccessibleName=label;
        Cursor=Cursors.Hand;
        FlatStyle=FlatStyle.Flat;
        FlatAppearance.BorderSize=0;
        DoubleBuffered=true;
    }

    internal static GraphicsPath Round(Rectangle rect, int radius)
    {
        var path=new GraphicsPath();
        int diameter=2*radius;
        path.AddArc(rect.Left,rect.Top,diameter,diameter,180,90);
        path.AddArc(rect.Right-diameter,rect.Top,diameter,diameter,270,90);
        path.AddArc(rect.Right-diameter,rect.Bottom-diameter,diameter,diameter,0,90);
        path.AddArc(rect.Left,rect.Bottom-diameter,diameter,diameter,90,90);
        path.CloseFigure();
        return path;
    }
    protected override void OnMouseEnter(EventArgs args){base.OnMouseEnter(args);hovered=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs args){base.OnMouseLeave(args);hovered=false;Invalidate();}

    protected override void OnPaint(PaintEventArgs args)
    {
        var canvas=args.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        canvas.Clear(Glyph=="close" && Region!=null?Color.FromArgb(1,2,3):BackColor);
        if(Glyph=="close"){
            using var face=new SolidBrush(BackColor);
            canvas.FillEllipse(face,0,0,Width,Height);
        }
        canvas.ScaleTransform(Width/40f,Height/40f);
        bool main=Glyph is "send" or "stop";
        using var ink=new Pen(main?Color.White:Color.FromArgb(57,62,70),2.2f){StartCap=LineCap.Round,EndCap=LineCap.Round};
        if(main)canvas.FillEllipse(Glyph=="stop"?Brushes.Black:Brushes.DodgerBlue,2,2,36,36);
        else if(hovered)canvas.FillEllipse(Brushes.Gainsboro,1,1,38,38);
        PaintIcon(canvas,ink);
        if(Focused && ShowFocusCues)canvas.DrawEllipse(Pens.SlateBlue,1,1,38,38);
    }

    private void PaintIcon(Graphics canvas,Pen ink)
    {
        switch(Glyph){
            case "wave":DrawWave(canvas,ink);break;
            case "settings":
                canvas.DrawLine(ink,10,15,17,15);canvas.DrawLine(ink,23,15,30,15);
                canvas.DrawEllipse(ink,17,12,6,6);
                canvas.DrawLine(ink,10,25,13,25);canvas.DrawLine(ink,19,25,30,25);
                canvas.DrawEllipse(ink,13,22,6,6);break;
            case "close":canvas.DrawLine(ink,14,14,26,26);canvas.DrawLine(ink,26,14,14,26);break;
            case "stop":using(var shape=Round(new Rectangle(13,13,14,14),3))canvas.FillPath(Brushes.White,shape);break;
            case "send":
                canvas.DrawLine(ink,20,11,20,29);
                canvas.DrawLines(ink,new Point[]{new(12,19),new(20,11),new(28,19)});break;
            default:
                using(var capsule=Round(new Rectangle(16,9,8,14),4))canvas.DrawPath(ink,capsule);
                canvas.DrawArc(ink,12,12,16,15,0,180);
                canvas.DrawLine(ink,20,27,20,31);
                if(Glyph=="mute")canvas.DrawLine(ink,10,10,30,30);
                break;
        }
    }
}
