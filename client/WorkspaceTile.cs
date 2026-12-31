using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

internal static class Studio
{
    internal static readonly Color Black=Color.FromArgb(10,11,14),Rail=Color.FromArgb(15,16,19),
        Text=Color.FromArgb(245,241,234),Quiet=Color.FromArgb(172,174,183),Line=Color.FromArgb(51,52,58),
        Orange=Color.FromArgb(255,97,61),Surface=Color.FromArgb(26,27,31);
    internal const string Face="Microsoft YaHei UI";
    internal static void Wing(Graphics g,float x,float y,float size,Color color)
    {
        var save=g.Save();
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TranslateTransform(x,y);g.ScaleTransform(size/56,size/56);
        using var brush=new SolidBrush(color);
        for(int i=0;i<3;i++){
            var d=i*14;
            g.FillPolygon(brush,new PointF[]{new(d,20),new(d+27,0),new(d+12,18),new(d+8,20)});
        }
        g.Restore(save);
    }
    [DllImport("user32.dll")]private static extern bool DestroyIcon(IntPtr icon);
    internal static Icon AppIcon()
    {
        using var bitmap=new Bitmap(64,64);
        using(var graphics=Graphics.FromImage(bitmap)){
            graphics.Clear(Black);
            Wing(graphics,4,22,56,Orange);
        }
        var handle=bitmap.GetHicon();
        try{using var wrapper=Icon.FromHandle(handle);return (Icon)wrapper.Clone();}
        finally{DestroyIcon(handle);}
    }

    internal static void Label(Graphics g,string text,Rectangle area,float size,Color tone,
        FontStyle style=FontStyle.Regular,TextFormatFlags align=TextFormatFlags.Left,string font=Face)
    {
        if(area.Width<=0||area.Height<=0)return;
        using var face=new Font(font,Math.Max(7,size),style,GraphicsUnit.Pixel);
        TextRenderer.DrawText(g,text,face,area,tone,align|TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|
            TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis);
    }
}

internal sealed class WorkspaceTile:Button
{
    private bool selected;
    private readonly StudioMotion hot,activation,pressure;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Selected{get=>selected;set{if(selected==value)return;selected=value;activation.Go(value?1:0,170);}}
    internal bool Live;
    internal TabGlider? Glider;
    private readonly string icon;
    internal WorkspaceTile(string label,string glyph,Action pressed)
    {
        Text=AccessibleName=label;icon=glyph;Cursor=Cursors.Hand;
        hot=new(this,_=>Invalidate());activation=new(this,_=>Invalidate());pressure=new(this,_=>Invalidate());
        MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left)pressure.Go(1,65);};
        MouseUp+=(_,_)=>pressure.Go(0,135);
        MouseCaptureChanged+=(_,_)=>{if(!Capture)pressure.Go(0,125);};
        FlatStyle=FlatStyle.Flat;TabStop=DoubleBuffered=ResizeRedraw=true;
        BackColor=Studio.Rail;
        Size=new(60,55);Margin=Padding.Empty;
        Click+=(_,_)=>pressed();
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hot.Go(1,95);Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hot.Go(0,140);pressure.Go(0,110);Invalidate();}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor??Studio.Rail);
        if(Name.StartsWith("window-")){DrawCaption(g);return;}
        if(Width<12||Height<12)return;
        Color tone=StudioMotion.Mix(StudioMotion.Mix(Color.FromArgb(183,186,195),Studio.Text,hot.Value),Studio.Orange,activation.Value);
        if(icon.Length==0){
            using var wash=new SolidBrush(Color.FromArgb((int)(hot.Value*19),255,238,215));
            g.FillRoundedRectangle(wash,new Rectangle(3,3,Width-6,Height-10),new Size(7,7));
            var bounds=ClientRectangle;
            bounds.Offset(0,(int)Math.Round(pressure.Value*2-hot.Value));
            Studio.Label(g,Text,bounds,14*DeviceDpi/96f,tone,FontStyle.Regular,TextFormatFlags.HorizontalCenter);
            Glider?.Draw(g,this);
        }else DrawRail(g,tone);
        if(Live)g.FillEllipse(Brushes.OrangeRed,Width-16,8,7,7);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }

    private void DrawCaption(Graphics canvas)
    {
        float scale=DeviceDpi/96f;
        if(Name=="window-0"){
            Studio.Wing(canvas,13*scale,Height/2-7*scale,38*scale,StudioMotion.Mix(Studio.Text,Studio.Orange,hot.Value));
            Studio.Label(canvas,"E I K O",new((int)(62*scale),0,Width-(int)(65*scale),Height),
                         19*scale,Studio.Text,FontStyle.Bold,TextFormatFlags.Left,"Segoe UI");
            return;
        }
        canvas.Clear(StudioMotion.Mix(Parent?.BackColor??Studio.Black,Name=="window-1"?Color.FromArgb(183,47,48):Studio.Surface,hot.Value));
        using var line=new Pen(StudioMotion.Mix(Color.FromArgb(189,191,200),Studio.Text,hot.Value),1.3f);
        canvas.TranslateTransform(Width/2f,Height/2f);canvas.ScaleTransform(scale,scale);
        if(Name=="window-1"){canvas.DrawLine(line,-5,-5,5,5);canvas.DrawLine(line,-5,5,5,-5);}
        else if(Name=="window-2")canvas.DrawRectangle(line,-5,-5,10,10);
        else canvas.DrawLine(line,-6,0,6,0);
    }

    private void DrawRail(Graphics canvas,Color tone)
    {
        var scale=Math.Min(DeviceDpi/96f,Height/55f);
        bool plus=Name=="nav-new";
        var area=new RectangleF(8,2,Width-16,Height-4);
        using var outline=new GraphicsPath();
        outline.AddRoundedRectangle(area,new SizeF(12,12));
        if(activation.Value>0||hot.Value>0){
            Color surface=StudioMotion.Mix(Studio.Rail,Color.FromArgb(33,34,39),hot.Value);
            using var fill=new SolidBrush(StudioMotion.Mix(surface,Color.FromArgb(53,32,28),activation.Value));
            canvas.FillPath(fill,outline);
        }
        if(activation.Value>0){
            float extent=Height*.47f*activation.Value;
            using var edge=new SolidBrush(Studio.Orange);
            canvas.FillRoundedRectangle(edge,new RectangleF(2,(Height-extent)/2,3*scale,extent),new SizeF(1,1));
        }
        if(plus)tone=Studio.Orange;
        var transform=canvas.Save();
        canvas.TranslateTransform(Width/2f,Height*.37f-hot.Value*1.5f+pressure.Value*1.7f);
        float zoom=scale*(1+.045f*hot.Value-.10f*pressure.Value);
        canvas.ScaleTransform(zoom,zoom);
        using var pen=new Pen(tone,1.65f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
        if(plus)canvas.RotateTransform(90*hot.Value);
        if(Name=="nav-settings")canvas.RotateTransform(32*hot.Value);
        DrawSymbol(canvas,pen);
        canvas.Restore(transform);
        int y=(int)(Height*.59);
        Studio.Label(canvas,ShortLabel(),new(0,y,Width,Height-y-(int)(5*scale)),
            12*scale,tone,FontStyle.Regular,TextFormatFlags.HorizontalCenter);
    }

    private string ShortLabel()=>Name switch{
        "nav-new"=>"新建","nav-search"=>"搜索","nav-history"=>"历史","nav-chat"=>"对话",
        "nav-books"=>"知识库","nav-bench"=>"研究室","nav-voice"=>"语音","nav-computer"=>"控制",_=>"设置"};

    private void DrawSymbol(Graphics g,Pen pen)
    {
        switch(Name){
            case "nav-new":
                g.DrawLine(pen,-7,0,7,0);g.DrawLine(pen,0,-7,0,7);break;
            case "nav-search":
                g.DrawEllipse(pen,-9,-9,14,14);g.DrawLine(pen,3,3,9,9);break;
            case "nav-history":
                g.DrawArc(pen,-9,-9,18,18,196,302);
                g.DrawLines(pen,new Point[]{new(-9,-8),new(-9,-2),new(-4,-3)});
                g.DrawLines(pen,new Point[]{new(0,-5),new(0,0),new(4,2)});break;
            case "nav-voice":
                for(int i=-2;i<=2;i++){int h=9-3*Math.Abs(i);g.DrawLine(pen,4*i,-h,4*i,h);}break;
            case "nav-computer":
                g.DrawRoundedRectangle(pen,new RectangleF(-10,-8,20,14),new SizeF(3,3));
                g.DrawLine(pen,-5,9,5,9);g.DrawLine(pen,0,6,0,9);break;
            default:DrawTool(g,pen);break;
        }
    }

    private void DrawTool(Graphics g,Pen pen)
    {
        if(Name=="nav-bench"){
            g.DrawLine(pen,-4,-9,4,-9);
            g.DrawLines(pen,new Point[]{new(-3,-9),new(-3,-2),new(-9,8),new(9,8),new(3,-2),new(3,-9)});
            g.DrawLine(pen,-4,2,4,2);
        }else if(Name=="nav-books"){
            for(int i=-1;i<=1;i+=2){
                g.DrawBezier(pen,0,-6,3*i,-8,7*i,-8,10*i,-7);
                g.DrawBezier(pen,0,8,3*i,6,7*i,6,10*i,7);
                g.DrawLine(pen,10*i,-7,10*i,7);
            }
            g.DrawLine(pen,0,-6,0,8);
        }else if(Name=="nav-chat"){
            g.DrawRoundedRectangle(pen,new RectangleF(-10,-8,20,15),new SizeF(5,5));
            g.DrawLine(pen,-4,-2,4,-2);g.DrawLine(pen,-4,2,1,2);
            g.DrawLine(pen,-3,7,-6,10);
        }else{
            g.DrawEllipse(pen,-7,-7,14,14);g.DrawEllipse(pen,-2.5f,-2.5f,5,5);
            for(int i=0;i<8;i++){g.DrawLine(pen,0,7,0,9);g.RotateTransform(45);}
        }
    }
}
