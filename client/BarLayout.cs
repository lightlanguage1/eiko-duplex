using System.Drawing.Drawing2D;

internal sealed partial class CommandBar
{
    private static readonly Color Paper=Color.FromArgb(246,247,250), Ink=Color.FromArgb(29,33,42);
    private static readonly Color Muted=Color.FromArgb(93,99,140), Line=Color.FromArgb(219,222,241);
    private readonly TextBox prompt=new() {BorderStyle=BorderStyle.None,PlaceholderText="控制电脑",MaxLength=1000};
    private readonly Label cue=new(){Text="控制电脑",ForeColor=Muted,Cursor=Cursors.IBeam,AutoEllipsis=true};
    private readonly Label state=new(){AutoEllipsis=true,ForeColor=Muted};
    private readonly LivingOrb mark=new(){Cursor=Cursors.Hand};
    private readonly BarButton stop=new("stop","停止"), go=new("mic","语音"), dismiss=new("close","收起");
    private readonly RichTextBox answer=new(){ReadOnly=true,BorderStyle=BorderStyle.None,DetectUrls=false,ScrollBars=RichTextBoxScrollBars.Vertical};
    private readonly PictureBox picture=new(){SizeMode=PictureBoxSizeMode.Zoom,BackColor=Ink};
    private readonly Button allow=new(){Text="确认本次操作"}, deny=new(){Text="取消"};
    private readonly ContextMenuStrip settings=new();
    private readonly ToolTip hints=new();
    private Point origin;
    private float px,py;
    private bool approval, expanded, showPicture=true;
    private int Units(int size)=>LogicalToDeviceUnits(size);
    private void BuildLayout()
    {
        AutoScaleMode=AutoScaleMode.None;
        BackColor=Color.FromArgb(1,2,3);
        hints.InitialDelay=650;
        ForeColor=Ink;
        Font=new Font("Microsoft YaHei UI",10);
        prompt.BackColor=answer.BackColor=Paper;
        prompt.ForeColor=answer.ForeColor=Ink;
        state.Font=new Font(Font.FontFamily,8.5f);
        state.BackColor=cue.BackColor=Paper;
        state.ForeColor=Ink;
        state.TextAlign=ContentAlignment.MiddleLeft;
        state.Cursor=Cursors.Hand;
        state.UseMnemonic=false;
        prompt.Multiline=true;
        prompt.AcceptsReturn=true;
        prompt.ScrollBars=ScrollBars.None;
        prompt.AccessibleName="控制电脑";
        foreach(var button in new[]{stop,go,dismiss})button.BackColor=Paper;
        prompt.PlaceholderText="";
        prompt.Controls.Add(cue);
        AttachDrag(cue,OpenComposer);
        Controls.AddRange([progress,mark,prompt,state,stop,go,dismiss,answer,picture,allow,deny]);
        ContextMenuStrip=settings;
        InstallMotion();
        WireControls();
        BuildMenu();
        InitScene();
        Status(preview?"就绪":"连接本地引擎…");
        DpiChanged+=(_,_)=>ResizeBar();
    }

    private void WireControls()
    {
        AttachDrag(mark,ToggleComposer);
        AttachDrag(state,OpenComposer);
        AttachDrag(progress,ToggleDetails);
        prompt.Enter+=(_,_)=>{if(!preview && !folded)composing=true;Invalidate();};
        prompt.Leave+=(_,_)=>Invalidate();
        prompt.ContextMenuStrip=settings;
        hints.SetToolTip(progress,"查看任务详情");
        hints.SetToolTip(state,"点击继续输入 · 右键设置");
        AttachDrag(this,OpenComposer);
        prompt.TextChanged+=(_,_)=>ResizeBar();
        prompt.KeyDown+=HandleInput;
        go.Click+=(_,_)=>{if(prompt.Text.Trim().Length>0)SendText();else ToggleMic();};
        dismiss.Click+=(_,_)=>{expanded=false;follow=false;ResizeBar();};
        allow.Click+=(_,_)=>Decide(true);
        deny.Click+=(_,_)=>Decide(false);
        stop.Click+=(_,_)=>StopAction();
        picture.Paint+=DrawPointer;
        hints.SetToolTip(mark,"点击输入 · 拖动位置 · 右键设置");
        hints.SetToolTip(stop,"停止当前操作并关闭麦克风 · Esc");
        foreach(var button in new[]{allow,deny}){
            button.FlatStyle=FlatStyle.Flat;
            button.FlatAppearance.BorderSize=0;
            button.BackColor=button==allow?Ink:Line;
            button.ForeColor=button==allow?Color.White:Ink;
        }
    }

    private readonly ToolStripMenuItem followWindow=new("跟随当前窗口"){CheckOnClick=true,Checked=true};
    private string observedView="";
    private readonly ToolStripMenuItem recordVoice=new("下次通话保留本机原声"){CheckOnClick=true};

    /// <summary>Open the local journal viewer without showing a shell window.</summary>
    private void OpenSessionFolder()
    {
        string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"EIKO","Sessions");
        try{
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder){UseShellExecute=true});
        }catch(Exception error) when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
            ShowAnswer(error.Message);
        }
    }

    private void BuildMenu()
    {
        settings.Font=Font;
        settings.Items.Add("EIKO 工作台",null,(_,_)=>ShowHome());
        settings.Items.Add("查看当前操作",null,(_,_)=>ToggleDetails());
        settings.Items.Add("输入指令",null,(_,_)=>OpenComposer());
        settings.Items.Add("重新连接",null,(_,_)=>Connect());
        settings.Items.Add("切换麦克风    Ctrl+M",null,(_,_)=>ToggleMic());
        settings.Items.Add("打断播报",null,(_,_)=>InterruptSpeech());
        settings.Items.Add("停止当前操作",null,(_,_)=>StopAction());
        settings.Items.Add(new ToolStripSeparator());
        settings.Items.Add("对话和任务记录    Ctrl+H",null,(_,_)=>ShowHistory());
        settings.Items.Add("本机对话和操作日志",null,(_,_)=>OpenSessionFolder());
        settings.Items.Add(recordVoice);
        settings.Items.Add("收起详情",null,(_,_)=>Collapse());
        var previewItem=new ToolStripMenuItem("显示后台窗口"){Checked=true,CheckOnClick=true};
        previewItem.CheckedChanged+=(_,_)=>{showPicture=previewItem.Checked;ResizeBar();};
        settings.Items.Add(previewItem);
        settings.Items.Add(followWindow);
        followWindow.Click+=(_,_)=>session?.FollowWindow(followWindow.Checked);
        settings.Items.Add("停止观察窗口",null,(_,_)=>{
            followWindow.Checked=false;
            session?.FollowWindow(false);
        });
        settings.Items.Add("共享主屏幕…",null,(_,_)=>SetMedia("主屏幕"));
        settings.Items.Add("开启摄像头…",null,(_,_)=>SetMedia("摄像头"));
        settings.Items.Add("停止共享和视频",null,(_,_)=>SetMedia(""));
        var volume=new TrackBar{Maximum=100,Value=85,TickStyle=TickStyle.None,Width=145,Height=25,AutoSize=false};
        volume.ValueChanged+=(_,_)=>{loudness=volume.Value;if(audio!=null)audio.Volume=loudness;};
        settings.Items.Add("播放音量");
        settings.Items.Add(new ToolStripControlHost(volume));
        settings.Items.Add("解除窗口连接…",null,(_,_)=>ResetDesktop());
        settings.Items.Add("结束通话",null,(_,_)=>EndCall("已断开"));
        settings.Items.Add("隐藏到托盘",null,(_,_)=>Hide());
        settings.Items.Add("退出",null,(_,_)=>Quit());
    }

    private void UpdateButton()
    {
        cue.Visible=prompt.TextLength==0 && editing;
        go.AccessibleName=prompt.Text.Trim().Length>0?"发送":microphone?"静音":"开始语音";
        go.Glyph=Pending?"spinner":prompt.Text.Trim().Length>0?"send":microphone?"wave":"mic";
        hints.SetToolTip(go,go.Glyph=="send"?"发送":microphone?"关闭麦克风":"开始语音");
        go.Invalidate();
    }

    private void DrawPointer(object? sender,PaintEventArgs args)
    {
        if(picture.Image is not Image image)return;
        float ratio=Math.Min((float)picture.Width/image.Width,(float)picture.Height/image.Height);
        var canvas=args.Graphics;
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        canvas.TranslateTransform(picture.Width/2f+(px-.5f)*image.Width*ratio,picture.Height/2f+(py-.5f)*image.Height*ratio);
        Point[] pointer=[new(0,0),new(5,18),new(9,12),new(17,10)];
        canvas.FillPolygon(Brushes.DodgerBlue,pointer);
        canvas.DrawPolygon(Pens.White,pointer);
    }
}
