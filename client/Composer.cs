using System.Drawing.Drawing2D;
using System.Text.Json;

internal sealed partial class CommandBar
{
    private bool composing,follow,reopen,halted;
    private bool editing,folded;
    private bool Resting => folded && !approval && !expanded && !composing;
    private bool IdleOrb => Resting && !Active;
    private int PillWidth() => Math.Clamp(TextRenderer.MeasureText(PillText(),state.Font).Width+Units(42),Units(82),Units(208));
    private const int RestSide=44;
    private void FoldOnBlur()
    {
        if(quitting || !Visible || approval || settings.Visible || IsDisposed)return;
        if(Resting)return;
        folded=true;
        reopen=false;
        Collapse();
    }
    private bool inputVisible => !approval && (composing || (!Active && !Resting));
    private string actionTitle="";
    private int savedStart,savedLength;
    private const int EntryWidth=244,EntryHeight=34,OrbSide=58;
    private Rectangle mini;
    private readonly Label progress=new(){AutoEllipsis=true,ForeColor=Ink,BackColor=Paper,
        TextAlign=ContentAlignment.MiddleCenter,UseMnemonic=false,Cursor=Cursors.Hand};
    private readonly Dictionary<string,string> running=new();
    private string statusText="就绪";
    private Rectangle rim,card;
    private bool Active => !halted && (microphone || queued.Length>0 || running.Count>0 || (session!=null && !ready) || actionTitle.Length>0);
    private bool NeedsPill => !inputVisible;
    private bool ShowOrb => Resting || (microphone && ready && !inputVisible && !approval);
    private void AttachDrag(Control surface,Action tap)
    {
        bool dragged=false;
        surface.MouseDown+=(_,args)=>{origin=args.Location;dragged=false;};
        surface.MouseMove+=(_,args)=>{
            if(args.Button!=MouseButtons.Left)return;
            int dx=args.X-origin.X,dy=args.Y-origin.Y;
            if(!dragged && Math.Abs(dx)+Math.Abs(dy)<Units(4))return;
            dragged=true;
            Left+=dx; Top+=dy;
        };
        surface.MouseUp+=(_,args)=>{
            if(args.Button!=MouseButtons.Left)return;
            if(dragged)FitScreen();else tap();
        };
    }

    private void HandleInput(object? sender,KeyEventArgs args)
    {
        if(args.KeyCode!=Keys.Enter || args.Shift)return;
        args.SuppressKeyPress=true;
        reopen=args.Control;
        SendText();
    }

    private void ToggleComposer()
    {
        if(composing)FoldOnBlur();else OpenComposer();
    }

    private void OpenComposer()
    {
        if(approval)return;
        folded=false;
        composing=true;
        if(unreadReply && answer.TextLength>0){
            expanded=follow=true;
            unreadReply=false;
        }
        ResizeBar();
        if(!preview && GetForegroundWindow()!=Handle)return;
        prompt.Focus();
        prompt.Select(Math.Min(savedStart,prompt.TextLength),savedLength);
    }

    private void Collapse()
    {
        if(prompt.Visible && composing){savedStart=prompt.SelectionStart;savedLength=prompt.SelectionLength;}
        composing=expanded=follow=false;
        ActiveControl=null;
        ResizeBar();
    }

    private void ToggleDetails()
    {
        if(approval)return;
        if(expanded){Collapse();return;}
        if(answer.TextLength==0)ShowHistory();
        else {expanded=follow=true;ResizeBar();}
    }

    private void ShowHistory()
    {
        if(approval)return;
        unreadReply=false;
        expanded=follow=true;
        ShowAnswer(history.ToString().Trim() is {Length:>0} text?text:"还没有对话");
    }

    private void Status(string message)
    {
        statusText=message;
        string summary="EIKO · "+message+(microphone?" · 麦克风开":"")+(media.Length>0?" · 共享中":"");
        tray.Text=summary[..Math.Min(60,summary.Length)];
        ResizeBar();
    }

    private string PillText()
    {
        string message=approval?"等待确认":Pending?"连接中":running.Count>0?running.Values.First():
            Speaking?"正在回答":actionTitle.Length>0?"思考中":microphone?
            (thoughtEnd>Environment.TickCount64?"思考中":"聆听中"):statusText;
        return message+(media.Length>0?" · 共享"+media:observedView.Length>0?" · "+observedView:"");
    }

    private void ResizeBar()
    {
        if (quitting)return;
        if(TweenVoice())return;
        SuspendLayout();
        int center=Left+Width/2;
        state.Text=PillText();
        int max=Math.Min(Units(474),Screen.FromControl(this).WorkingArea.Width-8);
        int pill=Math.Min(PillWidth(),max);
        int width=MeasureSurface(max,pill);
        int top=ShowOrb?Units(OrbSide-6):microphone?Units((OrbSide-EntryHeight)/2):0;
        int height=LayoutInput(width,pill,top);
        int bottom=LayoutDetails(width,LayoutProgress(width,height));
        foreach(Control child in Controls){
            child.Location=new Point(child.Left+Edge,child.Top+Edge);
        }
        if(!rim.IsEmpty)rim.Offset(Edge,Edge);
        if(!card.IsEmpty)card.Offset(Edge,Edge);
        if(!mini.IsEmpty)mini.Offset(Edge,Edge);
        width+=2*Edge;
        SetBounds(center-width/2,Top,width,bottom+2*Edge);
        if(Visible)FitScreen();
        PlaceClose();
        UpdateButton();
        ResumeLayout(false);
        Invalidate();
    }

    /// <summary>Size a compact task independent of editor width. O(1) per layout.</summary>
    private int MeasureSurface(int maximum,int pill)
    {
        if(IdleOrb)return Units(RestSide);
        if(expanded || approval)return maximum;
        return ShowOrb || (!inputVisible && !Pending)?pill:Math.Min(maximum,Units(EntryWidth));
    }

    private int LayoutInput(int width,int pill,int top)
    {
        if(IdleOrb)return LayoutIdleOrb(width);
        bool voice=ShowOrb;
        mark.Visible=voice;
        mark.Busy=running.Count>0 || actionTitle.Length>0;
        mark.SetBounds((width-Units(OrbSide))/2,0,Units(OrbSide),Units(OrbSide));
        editing=inputVisible || (Pending && !voice && !approval);
        prompt.Visible=go.Visible=editing;
        cue.Text=Pending?"正在连接…":media.Length>0?"正在共享"+media:microphone?"说话或输入":"控制电脑";
        state.Visible=!editing;
        stop.Visible=Active && !approval;
        int barWidth=editing?Math.Min(width,Units(EntryWidth)):pill;
        int extra=editing?Math.Min(4,prompt.GetLineFromCharIndex(prompt.TextLength))*prompt.Font.Height:0;
        rim=new Rectangle((width-barWidth)/2,top,barWidth,Units(voice?30:EntryHeight)+extra);
        int button=Units(voice?22:24);
        stop.SetBounds(rim.Right-button-Units(5),rim.Bottom-button-Units(voice?4:5),button,button);
        go.SetBounds(stop.Left-(Active?Units(26):0),stop.Top,button,button);
        state.Text=editing?"控制电脑":PillText();
        state.SetBounds(rim.X+Units(10),top+Units(3),barWidth-Units(39),rim.Height-Units(6));
        prompt.SetBounds(rim.X+Units(14),top+Units(8),go.Left-rim.X-Units(17),Units(21)+extra);
        cue.SetBounds(Units(2),0,prompt.Width-Units(2),Units(20));
        return rim.Bottom;
    }

    private int LayoutIdleOrb(int width)
    {
        editing=false;
        prompt.Visible=go.Visible=stop.Visible=state.Visible=false;
        rim=Rectangle.Empty;
        mark.Busy=false;
        mark.SetBounds(0,0,width,width);
        mark.Visible=true;
        return width;
    }

    private int LayoutProgress(int width,int top)
    {
        bool show=editing && Working && !expanded;
        progress.Visible=show;
        mini=Rectangle.Empty;
        if(!show)return top;
        progress.Text=PillText();
        int size=Math.Clamp(TextRenderer.MeasureText(progress.Text,progress.Font).Width+Units(30),Units(78),width);
        mini=new Rectangle((width-size)/2,top+Units(5),size,Units(27));
        progress.SetBounds(mini.Left+Units(10),mini.Top+Units(3),size-Units(20),Units(21));
        return mini.Bottom;
    }

    private int LayoutDetails(int width,int bottom)
    {
        bool show=expanded||approval;
        bool image=show && showPicture && picture.Image!=null;
        picture.Visible=image;
        answer.Visible=show;
        dismiss.Visible=show&&!approval;
        allow.Visible=deny.Visible=approval;
        card=Rectangle.Empty;
        if(!show)return bottom;
        int top=bottom+Units(7),offset=top+Units(10);
        if(image){
            picture.SetBounds(Units(12),offset,width-Units(24),Units(188));
            offset=picture.Bottom+Units(6);
        }
        int lines=Math.Clamp(answer.Lines.Length+answer.TextLength/30,1,approval?8:6);
        answer.SetBounds(Units(16),offset+Units(3),width-Units(approval?32:58),Units(10+lines*22));
        dismiss.SetBounds(width-Units(39),offset,Units(28),Units(28));
        allow.SetBounds(width-Units(140),answer.Bottom+Units(4),Units(122),Units(32));
        deny.SetBounds(allow.Left-Units(80),allow.Top,Units(74),allow.Height);
        int edge=(approval?allow.Bottom:answer.Bottom)+Units(12);
        card=new Rectangle(0,top,width,edge-top);
        return edge;
    }

    private void FitScreen()
    {
        var area=Screen.FromControl(this).WorkingArea;
        Left=Math.Clamp(Left,area.Left,Math.Max(area.Left,area.Right-Width));
        Top=Math.Clamp(Top,area.Top,Math.Max(area.Top,area.Bottom-Height));
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        if(renderer.Active || (preview && !replaying)){dirty=true;return;}
        base.OnPaint(args);
        var canvas=args.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        if(motion.Enabled){PaintMotion(canvas);return;}
        if(!rim.IsEmpty)PaintCapsule(canvas,rim,composing && !microphone && (prompt.Focused || preview));
        if(!mini.IsEmpty)PaintCapsule(canvas,mini,false);
        if(!card.IsEmpty)PaintCapsule(canvas,card,false);
    }

    private void PaintShadow(Graphics canvas,Rectangle bounds)
    {
        for(int i=6;i>0;i--){
            var box=Rectangle.Inflate(bounds,Units(i),Units(i));
            box.Offset(0,Units(2));
            using var shape=BarButton.Round(box,Math.Min(Units(17+i),box.Height/2));
            using var tint=new SolidBrush(Color.FromArgb(2+(6-i)*2,22,33,55));
            canvas.FillPath(tint,shape);
        }
    }

    private void PaintCapsule(Graphics canvas,Rectangle bounds,bool focus)
    {
        if(bounds.Width<3 || bounds.Height<3)return;
        if(!nativeFailed)PaintShadow(canvas,bounds);
        bounds.Inflate(-1,-1);
        using var path=BarButton.Round(bounds,Math.Min(Units(17),bounds.Height/2));
        using var fill=new SolidBrush(Paper);
        using var pen=new Pen(focus?Color.FromArgb(90,168,255):Line,focus?2:1);
        canvas.FillPath(fill,path);
        canvas.DrawPath(pen,path);
    }
}
