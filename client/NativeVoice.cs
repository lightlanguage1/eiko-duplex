/// <summary>One UI-thread bridge into the existing voice session. Opening the page does not start audio.</summary>
internal sealed partial class CommandBar
{
    private long connectedAt;
    internal string CallDuration
    {
        get{
            if(!ready)return "";
            var elapsed=TimeSpan.FromMilliseconds(Environment.TickCount64-connectedAt);
            return elapsed.ToString(elapsed.TotalHours<1?@"mm\:ss":@"hh\:mm\:ss");
        }
    }
    internal bool VoiceOpen=>session!=null || queued.Length>0 || microphone;
    internal bool VoiceLive=>ready;
    internal bool VoiceMic=>microphone;
    internal bool VoiceTalking=>Speaking || reply.Length>0;
    internal bool VoiceWorking=>running.Count>0 || actionTitle.Length>0;
    internal bool VoiceApproval=>approval;
    internal bool VoiceQueued=>queued.Length!=0;
    internal string VoiceHistory(int length)=>history.Length==length ? "" : history.ToString();
    internal string VoiceStatus=>ready?PillText():connecting||session!=null?statusText:
        statusText is "就绪" or "已断开" or "已停止" or "连接本地引擎…"?"麦克风已关闭":statusText;
    internal float VoiceEnergy=>Math.Max(microphone?mark.Level:0,audio?.PlaybackLevel??0);
    internal string VoiceTask=>approval?answer.Text:running.Count>0?string.Join("   ·   ",running.Values):
        actionTitle.Length>0?actionTitle:!ready && statusText.StartsWith("连接失败")?answer.Text:"";
    internal string VoiceSource=>media.Length>0?media:observedView.Length>0?observedView:
        followWindow.Checked?(ready?"跟随当前窗口":"连接后跟随当前窗口"):"仅对话";

    internal void VoiceMute()=>ToggleMic();
    internal void VoiceInterrupt()=>InterruptSpeech();
    internal void VoiceCancel()=>StopAction();
    internal void VoiceHangUp()=>EndCall("已断开");
    internal void VoiceSettings(Control anchor)=>settings.Show(anchor,new Point(0,anchor.Height));

    internal bool VoiceSubmit(string command)
    {
        if(approval || queued.Length!=0 || string.IsNullOrWhiteSpace(command))return false;
        string saved=prompt.Text;
        try{
            prompt.Text=command;
            SendText();
            return prompt.TextLength==0;
        }finally{prompt.Text=saved;}
    }
}

/// <summary>Local duplex work surface. Reuses the tray's audio and task stream. No additional socket.</summary>
internal sealed class NativeVoice:UserControl
{
    internal static readonly Color Night=Color.FromArgb(11,12,16), Lava=Color.FromArgb(255,100,56);
    private static readonly Color White=Color.FromArgb(247,245,241), Quiet=Color.FromArgb(174,173,178);
    private readonly CommandBar? owner;
    internal readonly VoiceField field=new();
    private readonly VoiceComposer composer=new();
    private readonly Label heading=Caption("语音对话",24,White,FontStyle.Bold);
    private readonly Label channel=Caption("E I K O    /    MiniCPM-o 5.5",10,Lava);
    private readonly Label live=Caption("麦克风已关闭",13,White);
    private readonly Label task=Caption("",10,Quiet);
    private readonly Label empty=Caption("打开麦克风说话，或在下方输入指令。",12,Quiet);
    private readonly VoiceKey mic=new("mic","开启麦克风"), end=new("end","结束通话"), send=new("send","发送");
    private readonly VoiceKey interrupt=new("barge","打断播报"), cancel=new("cancel","停止操作");
    private readonly VoiceKey settingsKey=new("more","通话设置"), details=new("details","打开桌面助手");
    private readonly TextBox input=new(){BorderStyle=BorderStyle.None,Multiline=true,MaxLength=1000,
        BackColor=VoiceComposer.Surface,ForeColor=White,PlaceholderText="输入指令…",Font=new("Microsoft YaHei UI",12)};
    private readonly RichTextBox transcript=new(){Visible=false,ReadOnly=true,BorderStyle=BorderStyle.None,
        BackColor=Night,ForeColor=White,DetectUrls=false,HideSelection=false,Font=new("Microsoft YaHei UI",12),
        ScrollBars=RichTextBoxScrollBars.Vertical};
    private readonly Label source=Caption("",9,Quiet);
    private readonly Label duration=Caption("",11,Quiet);
    private readonly VoiceRefresh clock;
    private readonly StudioScroll transcriptPane;
    internal bool Refreshing=>clock.Running;
    private readonly ToolTip hints=new(){InitialDelay=420};
    private int seen;
    internal bool IsLive=>owner?.VoiceLive==true;
    internal bool MicOn=>owner?.VoiceMic==true;

    internal NativeVoice(CommandBar? owner)
    {
        this.owner=owner;
        DoubleBuffered=true;
        BackColor=Night;
        live.TextAlign=ContentAlignment.MiddleCenter;
        duration.TextAlign=ContentAlignment.MiddleRight;
        Controls.AddRange([channel,duration,heading,empty,transcript,field,composer,mic,end,interrupt,cancel,details,live,task]);
        composer.Controls.AddRange([input,send,source,settingsKey]);
        transcriptPane=StudioScroll.Attach(transcript);
        transcriptPane.Hide();
        transcript.Show();
        ConnectActions();
        Resize+=(_,_)=>ArrangeVoice();
        clock=new VoiceRefresh(this,RefreshVoice,180);
        RefreshVoice();
        ArrangeVoice();
    }

    private static Label Caption(string text,float size,Color ink,FontStyle style=FontStyle.Regular)=>new(){
        Text=text,BackColor=Color.Transparent,ForeColor=ink,Font=new("Microsoft YaHei UI",size,style),
        UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};

    private void Bind(VoiceKey key,Action call)
    {
        hints.SetToolTip(key,key.AccessibleName);
        key.Enabled=owner!=null;
        key.Click+=(_,_)=>{call();RefreshVoice();};
    }

    private void ConnectActions()
    {
        Bind(mic,()=>owner?.VoiceMute());
        Bind(end,()=>owner?.VoiceHangUp());
        Bind(interrupt,()=>owner?.VoiceInterrupt());
        Bind(cancel,()=>owner?.VoiceCancel());
        Bind(details,()=>owner?.Reveal());
        Bind(send,Submit);
        Bind(settingsKey,()=>owner?.VoiceSettings(settingsKey));
        input.KeyDown+=(_,args)=>{
            if(args.KeyCode!=Keys.Enter||args.Shift)return;
            args.SuppressKeyPress=true;
            if(send.Enabled)send.PerformClick();
        };
        input.TextChanged+=(_,_)=>RefreshSend();
    }

    private void Submit()
    {
        if(owner?.VoiceSubmit(input.Text)==true)input.Clear();
    }

    private void RefreshSend()
    {
        send.Enabled=owner!=null&&!owner.VoiceApproval&&!owner.VoiceQueued&&!string.IsNullOrWhiteSpace(input.Text);
    }

    private void UpdateMic(bool enabled)
    {
        if(mic.Active==enabled)return;
        mic.Active=enabled;
        hints.SetToolTip(mic,mic.AccessibleName=enabled?"关闭麦克风":"开启麦克风");
    }

    private void RefreshVoice()
    {
        bool audible=owner?.VoiceTalking==true;
        bool working=owner?.VoiceWorking==true;
        bool open=owner?.VoiceOpen==true;
        clock.SetInterval(IsLive?46:180);
        field.UpdateEnergy(owner?.VoiceEnergy??0,IsLive,audible);
        UpdateMic(MicOn);
        end.Enabled=open;
        interrupt.Enabled=IsLive&&audible;
        cancel.Enabled=working;
        live.Text=owner?.VoiceStatus??"麦克风已关闭";
        live.ForeColor=MicOn?Lava:White;
        duration.Text=owner?.CallDuration??"";
        source.Text=owner?.VoiceSource??"未连接";
        string operation=owner?.VoiceTask??"";
        task.Text=operation.Length>0?operation:open?"暂无后台任务":"未连接    ·    麦克风关闭";
        empty.Text=MicOn?"说点什么，回复会显示在这里。":"打开麦克风说话，或在下方输入指令。";
        task.ForeColor=working?Lava:Quiet;
        if(details.Active!=(owner?.VoiceApproval==true)){details.Active=!details.Active;details.Invalidate();}
        RefreshSend();
        UpdateTranscript(owner?.VoiceHistory(seen)??"");
    }

    private void UpdateTranscript(string log)
    {
        if(log.Length==0)return;
        empty.Hide();
        transcriptPane.Show();
        int caret=transcript.SelectionStart, selected=transcript.SelectionLength;
        bool tail=caret+selected>=transcript.TextLength && selected==0;
        int start=seen<=log.Length?seen:0;
        if(start==0)transcript.Clear();
        string part=log[start..];
        seen=log.Length;
        transcript.Select(transcript.TextLength,0);
        transcript.SelectionColor=part.StartsWith("\n你    ")||part.StartsWith("你    ")?Lava:White;
        transcript.AppendText(part.Replace("\nEIKO    ","\n\nEIKO    ").Replace("\n你    ","\n\n你    "));
        if(tail){transcript.Select(transcript.TextLength,0);transcript.ScrollToCaret();}
        else transcript.Select(Math.Min(caret,transcript.TextLength),selected);
    }

    private void ArrangeVoice()
    {
        if(Width<500 || Height<350)return;
        int margin=Width/22, column=Width*50/100;
        int bottom=Height-ScaleVoice(42), top=ScaleVoice(42);
        int composeHeight=ScaleVoice(142);
        channel.SetBounds(margin,top,column-ScaleVoice(90),ScaleVoice(28));
        duration.SetBounds(channel.Right,top,ScaleVoice(90),channel.Height);
        heading.SetBounds(margin,channel.Bottom+ScaleVoice(6),column,ScaleVoice(56));
        composer.SetBounds(margin,bottom-composeHeight,column,composeHeight);
        int start=heading.Bottom+ScaleVoice(20);
        empty.SetBounds(margin,start,column,ScaleVoice(40));
        transcriptPane.SetBounds(margin,start,column,Math.Max(40,composer.Top-start-ScaleVoice(25)));
        LayoutEntry();
        LayoutField(composer.Right+margin/2,Width-margin/2,bottom);
    }

    private int ScaleVoice(int pixels)=>LogicalToDeviceUnits(pixels);

    private void LayoutEntry()
    {
        int inset=ScaleVoice(20),size=ScaleVoice(42);
        input.SetBounds(inset,inset,composer.Width-2*inset,composer.Height-size-2*inset);
        send.SetBounds(composer.Width-size-inset,composer.Height-size-inset/2,size,size);
        settingsKey.SetBounds(inset/2,send.Top,size,size);
        source.SetBounds(settingsKey.Right+inset/2,send.Top,send.Left-settingsKey.Right-inset,size);
    }

    private void LayoutField(int left,int right,int bottom)
    {
        int center=(left+right)/2,button=ScaleVoice(58),gap=ScaleVoice(19);
        int line=bottom-ScaleVoice(53),controls=line-gap*2-button;
        mic.SetBounds(center-button-gap/2,controls,button,button);
        end.SetBounds(center+gap/2,controls,button,button);
        interrupt.SetBounds(end.Right+gap,controls+gap/2,button-gap,button-gap);
        live.SetBounds(left,controls-ScaleVoice(56),right-left,ScaleVoice(42));
        field.SetBounds(left,ScaleVoice(8),right-left,Math.Max(15,live.Top-ScaleVoice(10)));
        cancel.SetBounds(right-gap*2-gap, line+3,gap*2,gap*2);
        details.SetBounds(left+gap,line+3,gap*2,gap*2);
        task.SetBounds(details.Right+gap/2,line,cancel.Left-details.Right-gap,gap*2+6);
    }

    /// <summary>Exercise visual feedback only on a detached preview surface; no media or command calls.</summary>
    internal async Task CheckInteractionAsync()
    {
        if(owner!=null||!Refreshing||send.Enabled||end.Enabled||MicOn||IsLive)
            throw new IOException("语音页未处于隔离验收状态");
        mic.Enabled=true;
        try{
            await mic.CheckFeedbackAsync();
            UpdateMic(true);
            if(!mic.Active||mic.AccessibleName!="关闭麦克风")throw new IOException("麦克风指示未更新");
            UpdateMic(false);
            if(mic.Active||mic.AccessibleName!="开启麦克风")throw new IOException("麦克风指示未恢复");
        }finally{mic.Enabled=false;}
        Hide();
        if(Refreshing)throw new IOException("语音页离开后仍在刷新");
        Show();
        if(!Refreshing||MicOn||IsLive)throw new IOException("语音页恢复异常");
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing){clock.Dispose(); hints.Dispose();}
        base.Dispose(disposing);
    }
}
