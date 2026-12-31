using System.Drawing.Drawing2D;

/// <summary>Shared Win32 control painting. All input stays with the standard WinForms control.</summary>
internal sealed class StudioButton:Button
{
    private readonly StudioMotion hover,press,ripple;
    private Point anchor;

    public StudioButton()
    {
        DoubleBuffered=ResizeRedraw=true;
        hover=new(this,_=>Invalidate());press=new(this,_=>Invalidate());
        ripple=new(this,_=>Invalidate(),1);
        MouseDown+=(_,e)=>{if(e.Button==MouseButtons.Left)BeginPress(e.Location);};
        MouseUp+=(_,_)=>press.Go(0,140);
        MouseCaptureChanged+=(_,_)=>{if(!Capture)press.Go(0,130);};
        KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Space&&!press.Running)BeginPress(new(Width/2,Height/2));};
        KeyUp+=(_,_)=>press.Go(0,130);
    }
    private void BeginPress(Point position)
    {
        anchor=position;
        press.Go(1,70);
        ripple.Set(0);
        ripple.Go(1,315);
    }

    private void PaintFeedback(Graphics canvas,GraphicsPath shape,bool primary)
    {
        if(!Enabled||hover.Value<=0&&ripple.Value>=1)return;
        var state=canvas.Save();
        canvas.SetClip(shape,System.Drawing.Drawing2D.CombineMode.Intersect);
        if(ripple.Value<1){
            float radius=Math.Max(Width,Height)*(.08f+1.1f*ripple.Value);
            using var flash=new SolidBrush(Color.FromArgb((int)(59*(1-ripple.Value)),primary?Color.White:Color.Coral));
            canvas.FillEllipse(flash,anchor.X-radius,anchor.Y-radius,radius*2,radius*2);
        }
        canvas.Restore(state);
        using var rim=new Pen(Color.FromArgb((int)(65*hover.Value),Color.AntiqueWhite),1);
        canvas.DrawPath(rim,shape);
    }

    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover.Go(1,120);}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover.Go(0,160);press.Go(0,100);}
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Width<6||Height<6)return;
        var canvas=e.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        canvas.Clear(Parent?.BackColor??Color.White);
        var inset=press.Value*1.8f;
        canvas.TranslateTransform(inset,inset);
        canvas.ScaleTransform((Width-inset*2)/Width,(Height-inset*2)/Height);
        bool round=Text=="↑"||Text=="■";
        using var path=StudioFrame.Shape(Width,Height,Math.Min(11,Height/3));
        if(round){path.Reset();path.AddEllipse(1,1,Width-3,Height-3);}
        bool primary=BackColor.R>150 && BackColor.G<150;
        Color light=Studio.Line;
        bool ivory=BackColor==Color.Ivory;
        var tone=ivory?Studio.Text:primary?Studio.Orange:BackColor.GetBrightness()>.56f?Studio.Surface:BackColor;
        var high=ivory?Color.White:primary?Color.FromArgb(255,135,99):Color.FromArgb(53,54,62);
        tone=StudioMotion.Mix(tone,high,hover.Value);
        tone=StudioMotion.Mix(tone,Studio.Black,press.Value*.18f);
        using var fill=new SolidBrush(tone);
        if(Enabled)canvas.FillPath(fill,path);else{using var dim=new SolidBrush(light);canvas.FillPath(dim,path);}
        PaintFeedback(canvas,path,primary||ivory);
        if(Focused&&ShowFocusCues)canvas.DrawPath(Pens.OrangeRed,path);
        var ink=!Enabled?Color.FromArgb(135,145,173):ivory||primary?Studio.Black:StudioMotion.Mix(Studio.Text,Color.White,hover.Value);
        var bounds=ClientRectangle;bounds.Offset(0,(int)Math.Round(press.Value));
        TextRenderer.DrawText(canvas,Text,Font,bounds,ink,TextFormatFlags.HorizontalCenter|
            TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
    }
}

internal sealed class StudioFrame:Panel
{
    internal static GraphicsPath Shape(int width,int height,int radius)
    {
        var outline=new GraphicsPath();
        outline.AddRoundedRectangle(new RectangleF(1,1,width-3,height-3),new SizeF(radius,radius));
        return outline;
    }
    private readonly StudioMotion focus;
    internal StudioFrame()
    {
        ResizeRedraw=DoubleBuffered=true;
        BackColor=Studio.Surface;
        focus=new(this,_=>Invalidate());
        Enter+=(_,_)=>focus.Go(1,180);Leave+=(_,_)=>focus.Go(0,190);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if(Width<8||Height<8)return;
        var canvas=e.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        canvas.Clear(Parent?.BackColor??Color.White);
        using var frame=Shape(Width,Height,Math.Min(20,Height/3));
        using var fill=new SolidBrush(BackColor);
        canvas.FillPath(fill,frame);
        using var border=new Pen(StudioMotion.Mix(Color.FromArgb(103,103,108),Studio.Orange,focus.Value),1.4f);
        canvas.DrawPath(border,frame);
    }
}

internal sealed class StudioPicker:ComboBox
{
    public StudioPicker()
    {
        DropDownStyle=ComboBoxStyle.DropDownList;
        FlatStyle=FlatStyle.Flat;
        DrawMode=DrawMode.OwnerDrawFixed;
        ItemHeight=28;
        BackColor=Studio.Surface;
        ForeColor=Studio.Text;
        Cursor=Cursors.Hand;
    }
    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if(e.Index<0||e.Index>=Items.Count)return;
        bool focus=(e.State&DrawItemState.ComboBoxEdit)==0 && (e.State&DrawItemState.Selected)!=0;
        using var brush=new SolidBrush(focus?Studio.Line:BackColor);
        e.Graphics.FillRectangle(brush,e.Bounds);
        var rect=Rectangle.Inflate(e.Bounds,-4,0);
        TextRenderer.DrawText(e.Graphics,GetItemText(Items[e.Index]),Font,rect,ForeColor,
            TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine);
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        const int Paint=15;
        if(message.Msg is not (Paint or 0x317 or 0x318)||Width<30||Height<12)return;
        using var canvas=message.Msg!=Paint && message.WParam!=0?Graphics.FromHdc(message.WParam):Graphics.FromHwnd(Handle);
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        using var frame=StudioFrame.Shape(Width,Height,9);
        using var erase=new SolidBrush(Parent?.BackColor??Studio.Rail);
        canvas.FillRectangle(erase,ClientRectangle);
        using var fill=new SolidBrush(BackColor);
        canvas.FillPath(fill,frame);
        using var stroke=new Pen(Focused?Studio.Orange:Color.SlateGray,1.6f);
        int x=Width-15,y=Height/2;
        canvas.DrawLines(stroke,new Point[]{new(x-4,y-2),new(x,y+2),new(x+4,y-2)});
        TextRenderer.DrawText(canvas,Text,Font,new Rectangle(8,0,Width-30,Height),ForeColor,
            TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPadding);
    }
}
