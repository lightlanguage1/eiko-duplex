using System.Drawing.Drawing2D;

/// <summary>Read-only projection of the same frame used by the tray. Must only be read on the UI thread.</summary>
internal sealed partial class CommandBar
{
    internal Image? WorkspaceImage=>picture.Image;
    internal PointF WorkspacePoint=>new(px,py);
    internal int WorkspaceJobs=>running.Count;
    internal void WorkspaceLog()=>OpenSessionFolder();
    internal void WorkspaceReset()=>ResetDesktop();
}

/// <summary>Interactive task surface. No global input, no secondary socket, no automatic connection.</summary>
internal sealed class NativeComputer:UserControl
{
    private static readonly Color Paper=Color.FromArgb(246,244,242),Hint=Color.FromArgb(169,170,177);
    private readonly CommandBar? owner;
    private readonly DesktopFrame screen;
    private readonly Label heading=Title("电脑控制",20,Paper,FontStyle.Bold);
    private readonly Label connection=Title("未连接",10,Hint);
    private readonly Label status=Title("当前未连接",10,Hint);
    private readonly VoiceComposer composer=new(),activity=new();
    private readonly TextBox input=new(){
        Multiline=true,MaxLength=1000,AcceptsReturn=true,BorderStyle=BorderStyle.None,
        Font=new("Microsoft YaHei UI",12),PlaceholderText="输入操作指令，或点按麦克风说话…",
        BackColor=VoiceComposer.Surface,ForeColor=Paper,AccessibleName="操作指令"};
    private readonly VoiceKey send=new("send","发送指令"),microphone=new("mic","开始语音");
    private readonly VoiceKey hangup=new("end","结束通话"),cancel=new("cancel","停止操作");
    private readonly VoiceKey menu=new("more","共享、视频与声音设置");
    private readonly Label source=Title("仅在你发出指令后连接",10,Hint);
    private readonly DeviceButton details=new("桌面助手"),openLog=new("本机日志");
    private readonly DeviceButton reset=new("解除连接");
    private readonly DeviceButton tasks=new("当前任务"),records=new("操作记录");
    private readonly DeviceButton approve=new("查看并确认操作");
    private readonly Label caption=Title("等待指令",15,Paper,FontStyle.Bold);
    private readonly Label summary=Title("",10,Hint);
    private readonly RichTextBox taskText=new(){
        BackColor=VoiceComposer.Surface,ForeColor=Paper,ReadOnly=true,BorderStyle=BorderStyle.None,
        DetectUrls=false,Font=new("Microsoft YaHei UI",11),ScrollBars=RichTextBoxScrollBars.Vertical};
    private readonly VoiceRefresh refresh;
    private readonly StudioScroll taskPane;
    internal bool Refreshing=>refresh.Running;
    private readonly ToolTip tips=new(){InitialDelay=350};
    private bool showLog;
    private string latestLog="",lastMessage="";

    internal bool IsLive=>owner?.VoiceLive==true;
    internal bool MicOn=>owner?.VoiceMic==true;
    internal bool HasFrame=>owner?.WorkspaceImage!=null;

    internal NativeComputer(CommandBar? owner)
    {
        this.owner=owner;
        screen=new DesktopFrame(owner);
        BackColor=NativeVoice.Night;
        DoubleBuffered=ResizeRedraw=true;
        connection.TextAlign=ContentAlignment.MiddleRight;
        Controls.AddRange([screen,heading,connection,status,activity,composer]);
        activity.Controls.AddRange([tasks,records,caption,summary,taskText,approve,openLog,details,reset,cancel]);
        composer.Controls.AddRange([input,send,microphone,hangup,menu,source]);
        taskPane=StudioScroll.Attach(taskText);
        BindActions();
        Resize+=(_,_)=>Arrange();
        refresh=new VoiceRefresh(this,UpdateState,150);
        UpdateState();
        Arrange();
    }

    private static Label Title(string text,float size,Color color,FontStyle style=FontStyle.Regular)=>new(){
        Text=text,ForeColor=color,BackColor=Color.Transparent,AutoEllipsis=true,UseMnemonic=false,
        TextAlign=ContentAlignment.MiddleLeft,Font=new("Microsoft YaHei UI",size,style)};

    private void Bind(Button key,Action action)
    {
        if(key is VoiceKey)tips.SetToolTip(key,key.AccessibleName);
        key.Enabled=owner!=null;
        key.Click+=(_,_)=>{action();UpdateState();};
    }

    private void BindActions()
    {
        Bind(send,()=>{if(owner?.VoiceSubmit(input.Text)==true)input.Clear();});
        Bind(menu,()=>owner?.VoiceSettings(menu));
        Bind(microphone,()=>owner?.VoiceMute());
        Bind(hangup,()=>owner?.VoiceHangUp());
        Bind(cancel,()=>owner?.VoiceCancel());
        Bind(openLog,()=>owner?.WorkspaceLog());
        Bind(details,()=>owner?.Reveal());
        Bind(approve,()=>owner?.Reveal());
        Bind(reset,()=>owner?.WorkspaceReset());
        tasks.Click+=(_,_)=>{showLog=false;UpdateState();};
        records.Click+=(_,_)=>{showLog=true;UpdateState();};
        input.TextChanged+=(_,_)=>RefreshSend();
        input.KeyDown+=(_,args)=>{
            if(args.KeyCode!=Keys.Enter||args.Shift)return;
            args.SuppressKeyPress=true;
            if(send.Enabled)send.PerformClick();
        };
    }

    private void RefreshSend()
    {
        send.Enabled=owner!=null && !owner.VoiceApproval && !owner.VoiceQueued && !string.IsNullOrWhiteSpace(input.Text);
    }

    private void UpdateState()
    {
        bool open=owner?.VoiceOpen==true;
        connection.Text=IsLive?"在线    "+owner?.CallDuration:open?"正在连接":"未连接";
        connection.ForeColor=IsLive?Color.PaleGreen:Hint;
        source.Text=owner?.VoiceSource??"尚未连接";
        status.Text=HasFrame?"后台画面    /    最近一次操作快照":"后台画面    /    暂无快照";
        screen.RefreshImage(IsLive);
        if(microphone.Active!=MicOn){
            microphone.Active=MicOn;
            microphone.Invalidate();
            tips.SetToolTip(microphone,microphone.AccessibleName=MicOn?"关闭麦克风":"开始语音");
        }
        hangup.Enabled=open;
        cancel.Enabled=owner?.VoiceWorking==true;
        reset.Enabled=IsLive;
        RefreshSend();
        UpdateActivity();
    }

    private void UpdateActivity()
    {
        string log=owner?.VoiceHistory(latestLog.Length)??"";
        if(log.Length!=0)latestLog=log;
        tasks.Selected=!showLog;
        records.Selected=showLog;
        int count=owner?.WorkspaceJobs??0;
        bool waiting=owner?.VoiceApproval==true;
        approve.Visible=waiting;
        if(waiting)approve.Selected=true;
        caption.Text=showLog?"本次运行记录":waiting?"等待确认":count>0?$"{count} 项操作进行中":
            owner?.VoiceWorking==true?"正在处理":IsLive?"已连接":"等待指令";
        summary.Text=owner?.VoiceOpen==true ? owner.VoiceStatus : "MiniCPM-o 5.5    /    本机";
        string message=showLog?(latestLog.Length>0?latestLog:"还没有操作记录。"):TaskDescription();
        if(lastMessage==message)return;
        lastMessage=message;
        taskText.Text=message;
        if(showLog){taskText.SelectionStart=taskText.TextLength;taskText.ScrollToCaret();}
    }

    private string TaskDescription()
    {
        if(owner?.VoiceTask is {Length:>0} operation)return operation;
        if(IsLive)return "可以继续输入任务，或切换到语音。操作画面和虚拟指针将在左侧更新。";
        return "输入你想完成的操作，发送后会连接本机助手。"+
            "\n\n点按麦克风可以随时补充要求。通过「更多」选择观察窗口或共享屏幕。"+
            "\n\n需要确认时，请在桌面助手中核对目标和操作。";
    }

    private int ScaleUnit(int pixels)=>LogicalToDeviceUnits(pixels);

    private void Arrange()
    {
        if(Width<540||Height<400)return;
        int inset=ScaleUnit(28),gap=ScaleUnit(22);
        int right=Math.Min(Math.Max(Width*35/100,ScaleUnit(315)),Width/2);
        int left=Width-right-2*inset-gap;
        int composerHeight=ScaleUnit(135);
        heading.SetBounds(inset,inset,left/2,ScaleUnit(45));
        connection.SetBounds(inset+left/2,inset,left/2,heading.Height);
        status.SetBounds(inset,heading.Bottom,left,ScaleUnit(38));
        activity.SetBounds(inset+left+gap,inset,right,Height-2*inset);
        composer.SetBounds(inset,Height-inset-composerHeight,left,composerHeight);
        screen.SetBounds(inset,status.Bottom+gap/2,left,Math.Max(40,composer.Top-status.Bottom-gap*3/2));
        PlaceComposer();
        PlaceActivity();
    }

    private void PlaceComposer()
    {
        int gap=ScaleUnit(16),diameter=ScaleUnit(42),baseline=composer.Height-diameter-gap;
        input.SetBounds(gap+4,gap,composer.Width-gap*2-8,baseline-gap-5);
        send.SetBounds(composer.Width-gap-diameter,baseline,diameter,diameter);
        microphone.SetBounds(send.Left-gap/2-diameter,baseline,diameter,diameter);
        hangup.SetBounds(microphone.Left-gap/2-diameter,baseline,diameter,diameter);
        menu.SetBounds(gap,baseline,diameter,diameter);
        source.SetBounds(menu.Right+gap/2,baseline,Math.Max(1,hangup.Left-menu.Right-gap),diameter);
    }

    private void PlaceActivity()
    {
        int gap=ScaleUnit(20),width=activity.Width-gap*2,button=ScaleUnit(40);
        int baseline=activity.Height-gap-button;
        tasks.SetBounds(gap,gap,width/2-3,button);
        records.SetBounds(gap+width/2+3,gap,width/2-3,button);
        caption.SetBounds(gap,tasks.Bottom+gap,width,button);
        summary.SetBounds(gap,caption.Bottom,width,ScaleUnit(35));
        cancel.SetBounds(gap+width-button,baseline,button,button);
        int cell=(width-button-12)/3;
        openLog.SetBounds(gap,baseline,cell,button);
        details.SetBounds(openLog.Right+4,baseline,cell,button);
        reset.SetBounds(details.Right+4,baseline,cell,button);
        approve.SetBounds(gap,baseline-gap-button,width,button);
        taskPane.SetBounds(gap,summary.Bottom+gap,width,Math.Max(30,approve.Top-summary.Bottom-gap*2));
    }

    /// <summary>Switch the actual tabs and check hidden-page suspension without a CommandBar.</summary>
    internal async Task CheckInteractionAsync()
    {
        if(owner!=null||!Refreshing||HasFrame||IsLive||MicOn||send.Enabled||hangup.Enabled)
            throw new IOException("电脑页未处于隔离验收状态");
        await records.CheckFeedbackAsync();
        records.PerformClick();
        if(!showLog||caption.Text!="本次运行记录")throw new IOException("操作记录未打开");
        tasks.PerformClick();
        if(showLog||caption.Text!="等待指令")throw new IOException("当前任务未恢复");
        Hide();
        if(Refreshing)throw new IOException("电脑页离开后仍在刷新");
        Show();
        if(!Refreshing||HasFrame||IsLive||MicOn)throw new IOException("电脑页恢复异常");
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing){refresh.Dispose();tips.Dispose();}
        base.Dispose(disposing);
    }

    private sealed class DeviceButton:VoiceActionButton
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool Selected{
            set=>SetSelected(value);
        }
        internal DeviceButton(string label)
        {
            AccessibleName=Text=label;
            Font=new("Microsoft YaHei UI",10);
            Cursor=Cursors.Hand;
            FlatStyle=FlatStyle.Flat;
            DoubleBuffered=true;
        }


        protected override void OnPaint(PaintEventArgs args)
        {
            var canvas=args.Graphics;
            canvas.Clear(Mix(VoiceComposer.Surface,NativeVoice.Lava,Pressed ? .17f : .055f*HoverProgress));
            var color=Enabled?Mix(Paper,NativeVoice.Lava,HoverProgress):Color.DimGray;
            using var rim=new Pen(Mix(Color.FromArgb(59,61,68),NativeVoice.Lava,SelectionProgress),1+SelectionProgress);
            float inset=(Width-18)*.5f*SelectionProgress;
            canvas.DrawLine(rim,inset,Height-2,Width-inset,Height-2);
            TextRenderer.DrawText(canvas,Text,Font,ClientRectangle,color,TextFormatFlags.HorizontalCenter|
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(canvas,ClientRectangle);
        }
    }
}

/// <summary>Paint a borrowed frame on the UI thread. Never maps clicks to global input.</summary>
internal sealed class DesktopFrame:Control
{
    private readonly CommandBar? owner;
    private Image? previous;
    private bool online;
    private readonly Font heading=new("Microsoft YaHei UI",14,FontStyle.Bold);
    private readonly Font body=new("Microsoft YaHei UI",10);
    internal DesktopFrame(CommandBar? owner)
    {
        this.owner=owner;
        DoubleBuffered=ResizeRedraw=true;
        BackColor=NativeVoice.Night;
        AccessibleName="后台工作画面";
    }

    internal void RefreshImage(bool live)
    {
        if(online==live && ReferenceEquals(previous,owner?.WorkspaceImage))return;
        previous=owner?.WorkspaceImage;online=live;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        if(Width<50||Height<50)return;
        var canvas=args.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        using var frame=new GraphicsPath();
        frame.AddRoundedRectangle(new RectangleF(1,1,Width-3,Height-3),new SizeF(14,14));
        using var border=new Pen(Color.FromArgb(64,64,71));
        using var fill=new SolidBrush(VoiceComposer.Surface);
        canvas.FillPath(fill,frame);
        canvas.SetClip(frame);
        if(owner?.WorkspaceImage is Image image)DrawFrame(canvas,image,owner.WorkspacePoint);
        else DrawGuide(canvas);
        canvas.ResetClip();
        canvas.DrawPath(border,frame);
    }

    private void DrawFrame(Graphics canvas,Image image,PointF pointer)
    {
        float ratio=Math.Min((float)Width/image.Width,(float)Height/image.Height);
        float width=image.Width*ratio,height=image.Height*ratio;
        var box=new RectangleF((Width-width)/2,(Height-height)/2,width,height);
        canvas.DrawImage(image,box);
        if(pointer.X is <0 or >1 || pointer.Y is <0 or >1)return;
        canvas.TranslateTransform(box.Left+pointer.X*width,box.Top+pointer.Y*height);
        canvas.ScaleTransform(DeviceDpi/96f,DeviceDpi/96f);
        Point[] arrow=[new(0,0),new(5,21),new(10,14),new(20,12)];
        using var ink=new SolidBrush(NativeVoice.Lava);
        canvas.FillPolygon(ink,arrow);canvas.DrawPolygon(Pens.White,arrow);
        canvas.ResetTransform();
    }

    private void PaintGrid(Graphics canvas,int center,int mid)
    {
        const int pitch=24;
        int across=(Width+pitch-1-center%pitch)/pitch;
        int down=(Height+pitch-1-mid%pitch)/pitch;
        var marks=new RectangleF[across*down];
        for(int i=0;i<across;i++)
            for(int j=0;j<down;j++)
                marks[i*down+j]=new(center%pitch+i*pitch,mid%pitch+j*pitch,1.5f,1.5f);
        using var dots=new SolidBrush(Color.FromArgb(58,56,62));
        canvas.FillRectangles(dots,marks);
        using var boundary=new GraphicsPath();
        boundary.AddEllipse(center-152,mid-150,304,270);
        using var glow=new PathGradientBrush(boundary){
            CenterColor=Color.FromArgb(38,239,104,57),SurroundColors=[Color.FromArgb(0,239,104,57)]};
        canvas.FillPath(glow,boundary);
    }

    private void DrawGuide(Graphics canvas)
    {
        int center=Width/2,mid=Height/2;
        PaintGrid(canvas,center,mid);
        using var path=new GraphicsPath();
        path.AddRoundedRectangle(new RectangleF(center-38,mid-67,76,49),new SizeF(7,7));
        using var outline=new Pen(Color.FromArgb(224,223,219),2f);
        using var accent=new Pen(NativeVoice.Lava,2f);
        canvas.DrawPath(outline,path);
        canvas.DrawLine(outline,center,mid-18,center,mid-8);
        canvas.DrawLine(outline,center-12,mid-8,center+12,mid-8);
        canvas.DrawLines(accent,new Point[]{new(center-22,mid-49),new(center-14,mid-43),new(center-22,mid-37)});
        canvas.DrawLine(accent,center-9,mid-37,center,mid-37);
        const TextFormatFlags flags=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis;
        string title=online?"等待应用画面":"尚未连接桌面";
        TextRenderer.DrawText(canvas,title,heading,new Rectangle(0,mid+14,Width,40),Color.WhiteSmoke,flags);
        TextRenderer.DrawText(canvas,"任务执行时，在此查看窗口和虚拟指针",body,
            new Rectangle(0,mid+57,Width,34),Color.FromArgb(179,179,183),flags);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){heading.Dispose();body.Dispose();previous=null;}
        base.Dispose(disposing);
    }
}
