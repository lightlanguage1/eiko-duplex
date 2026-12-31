using System.Runtime.InteropServices;
using static WorkspacePaths;

/// <summary>Single desktop window, with native non-client hit testing and keyboard navigation.</summary>
internal sealed partial class WorkspaceHome:Form
{
    private readonly Panel stage=new(){Dock=DockStyle.Fill,BackColor=Studio.Black};
    private readonly Panel rail=new(){Dock=DockStyle.Left,Width=78,BackColor=Studio.Rail};
    private readonly FlowLayoutPanel submenu=new(){Dock=DockStyle.Top,Height=44,Visible=false,BackColor=Studio.Rail};
    private readonly Dictionary<string,WorkspaceTile> links=new();
    private readonly ToolTip hints=new(){InitialDelay=300};
    private readonly ContextMenuStrip files=new(){BackColor=Studio.Surface,ForeColor=Studio.Text,ShowImageMargin=false};
    private readonly Action reveal,quit;
    private readonly CommandBar? owner;
    private readonly bool preview;
    private string selected="start",knowledge="shelf";
    private int revision;
    private readonly StudioMotion fade;
    private readonly SurfaceTransition enterPage,dockTransition;
    private readonly Panel notice=new(){Dock=DockStyle.Fill,BackColor=Studio.Black};
    private readonly Label message=new(){TextAlign=ContentAlignment.MiddleCenter,ForeColor=Studio.Text,Font=new(Studio.Face,11)};
    private readonly Button retry=new StudioButton{Text="重新连接",Size=new Size(118,38),BackColor=Studio.Orange};
    private readonly System.Windows.Forms.Timer micPoll=new(){Interval=600};
    protected override bool ShowWithoutActivation=>preview;
    private int Unit(int value)=>(int)Math.Round(value*DeviceDpi/96d);

    internal WorkspaceHome(Action reveal,Action quit,bool preview=false,string initial="start")
    {
        this.reveal=reveal;this.quit=quit;this.preview=preview;
        enterPage=new(this);dockTransition=new(this);
        fade=new(this,value=>{if(!preview)Opacity=Math.Clamp(.05+.95*value,0,1);});
        if(!preview)Opacity=.05;
        owner=reveal.Target as CommandBar;
        Text="EIKO";Icon=StartupCover.LoadIcon();
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.CenterScreen;BackColor=Studio.Black;
        DoubleBuffered=ResizeRedraw=KeyPreview=true;
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new Size(Math.Min(1360,area.Width),Math.Min(858,area.Height));
        MinimumSize=new Size(Math.Min(980,area.Width),Math.Min(640,area.Height));
        Controls.AddRange([stage,submenu,rail]);
        BuildHeader();BuildNavigation();BuildNotice();BuildFiles();
        Shown+=(_,_)=>{if(!preview)SelectPage(initial);};
        FormClosing+=(_,args)=>{if(!preview&&args.CloseReason==CloseReason.UserClosing){args.Cancel=true;Hide();}};
        micPoll.Tick+=(_,_)=>SyncMic();micPoll.Enabled=!preview;
    }

    internal void Present()
    {
        if(!Visible)Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        fade.Go(1,215);
        Activate();
    }

    private void FadeOut()
    {
        fade.Go(0,145,()=>{if(!IsDisposed&&!preview)Hide();});
    }

    private void SyncMic()
    {
        bool live=owner?.VoiceMic==true;
        var key=links["voice"];
        if(chat is {IsDisposed:false})chat.SetMicrophone(live);
        if(key.Live==live)return;
        key.Live=live;key.Invalidate();Invalidate();
    }

    private void BuildHeader()
    {
        Padding=new Padding(2,Unit(50),2,2);
        AddCaption("关闭","\uE8BB",1,Close);
        AddCaption("最大化或还原","\uE922",2,ToggleSize);
        AddCaption("最小化","\uE921",3,()=>WindowState=FormWindowState.Minimized);
        AddCaption("个人空间","",0,()=>SelectPage("start"));
    }

    private void AddCaption(string name,string icon,int index,Action press)
    {
        var button=new WorkspaceTile(name,icon,press){Name="window-"+index,TabStop=false};
        if(index==0){
            button.Text="";button.BackColor=Studio.Black;
            button.FlatAppearance.BorderSize=0;

        }
        void LayoutButton(){
            int width=Unit(index==0?176:42);
            button.SetBounds(index==0?6:Width-width*index-5,5,width,Math.Max(1,Padding.Top-10));
        }
        Controls.Add(button);LayoutButton();Resize+=(_,_)=>LayoutButton();
        hints.SetToolTip(button,name);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int left=Unit(193),height=Padding.Top;
        using var pen=new Pen(Studio.Line);
        e.Graphics.DrawLine(pen,0,height-1,Width,height-1);
        e.Graphics.DrawLine(pen,left,Unit(15),left,height-15);
        string label=selected=="start"?"个人空间":selected=="chat"?"对话   /   "+(chat?.CurrentTitle??"本地对话"):links.GetValueOrDefault(selected)?.Text??"";
        Studio.Label(e.Graphics,label,new(left+Unit(18),0,Width-left-Unit(364),height),Unit(16),Studio.Text);
        bool mic=owner?.VoiceMic==true;
        e.Graphics.FillEllipse(mic?Brushes.OrangeRed:Brushes.MediumSeaGreen,Width-Unit(275),height/2-4,8,8);
        Studio.Label(e.Graphics,mic?"麦克风开启":"本地运行",new(Width-Unit(257),0,Unit(108),height),Unit(14),Studio.Text);
    }

    private void BuildNavigation()
    {
        rail.Paint+=(_,e)=>{using var pen=new Pen(Studio.Line);e.Graphics.DrawLine(pen,rail.Width-1,0,rail.Width-1,rail.Height);};
        var stack=new Panel{Dock=DockStyle.Fill};
        rail.Controls.Add(stack);
        void Add(string key,string label,string glyph,Action press){
            var tab=new WorkspaceTile(label,glyph,press){Name="nav-"+key,AccessibleName=label};
            hints.SetToolTip(tab,label);links[key]=tab;stack.Controls.Add(tab);
        }
        Add("new","新建对话   Ctrl+N","\uE710",()=>OpenChatAction("new"));
        Add("search","搜索本地资料   Ctrl+K","\uE721",()=>SelectPage("shelf"));
        Add("history","历史会话   Ctrl+H","\uE81C",()=>OpenChatAction("history"));
        stack.Controls.Add(new Panel{Height=1,Width=30,BackColor=Studio.Line});
        Add("chat","本地对话","\uE8BD",()=>SelectPage("chat"));
        Add("books","知识库","\uE8F1",()=>SelectPage(knowledge));
        Add("bench","研究室","\uE9D2",()=>SelectPage("bench"));
        Add("voice","语音对话","\uE9D9",()=>SelectPage("voice"));
        Add("computer","电脑控制","\uE7F4",()=>SelectPage("computer"));
        var settings=new WorkspaceTile("设置与文件","\uE713",()=>files.Show(rail,new Point(rail.Width,rail.Height-220))){Dock=DockStyle.Bottom};
        settings.Name="nav-settings";settings.Height=Unit(62);
        rail.Controls.Add(settings);hints.SetToolTip(settings,settings.Text);
        stack.SizeChanged+=(_,_)=>ArrangeRail(stack);
        ArrangeRail(stack);
        BuildLibraryTabs();
    }

    private void ArrangeRail(Panel stack)
    {
        int y=Unit(10),width=stack.Width-1;
        if(width<1)return;
        int height=Math.Clamp((stack.Height-Unit(46))/8,36,Unit(67));
        foreach(Control control in stack.Controls){
            if(control is WorkspaceTile){
                control.SetBounds(0,y,width,height);
                y+=height;
            }else{
                control.SetBounds(width/4,y+Unit(10),width/2,1);y+=Unit(21);
            }
        }
    }

    private void BuildLibraryTabs()
    {
        var glider=new TabGlider(submenu);
        foreach(var (key,label) in new[]{("shelf","论文与源码"),("home","研究地图"),("lab","算子实验室"),("mathlab","交互计算"),("journal","研究日志")}){
            var button=new WorkspaceTile(label,"",()=>SelectPage(key)){Width=117,Height=41,Margin=Padding.Empty,Glider=glider,Name="book-"+key};
            links.Add(key,button);submenu.Controls.Add(button);
        }
    }

    private void BuildFiles()
    {
        files.Renderer=new ToolStripProfessionalRenderer(new NightColors());
        files.Items.Add("回到个人空间",null,(_,_)=>SelectPage("start"));
        files.Items.Add("对话设置",null,(_,_)=>OpenChatAction("settings"));
        files.Items.Add("悬浮助手",null,(_,_)=>reveal());
        files.Items.Add("返回上一页",null,(_,_)=>GoBack());
        AddFolder("项目目录",()=>Project);AddFolder("模型与数据",()=>StoreRoot);AddFolder("实验报告",()=>Path.Combine(Project,"reports"));
        files.Items.Add("退出 EIKO",null,(_,_)=>quit());
    }

    private void AddFolder(string name,Func<string> path)
    {
        files.Items.Add(name,null,(_,_)=>{
            try{OpenFolder(path());}catch(Exception error){MessageBox.Show(this,error.Message,"EIKO");}
        });
    }

    private void BuildNotice()
    {
        notice.Controls.AddRange([message,retry]);stage.Controls.Add(notice);
        retry.Click+=(_,_)=>SelectPage(selected);
        notice.Resize+=(_,_)=>{
            message.SetBounds(15,notice.Height/2-75,Math.Max(1,notice.Width-30),76);
            retry.Location=new Point((notice.Width-retry.Width)/2,notice.Height/2+16);
        };
    }

    private void Mark(string page)
    {
        selected=page;
        bool library=page is "shelf" or "home" or "lab" or "mathlab" or "journal";
        if(library)knowledge=page;
        submenu.Visible=library;
        if(library)links[page].Glider?.Select(links[page]);
        Text="EIKO   /   "+(page=="start"?"个人空间":links.GetValueOrDefault(page)?.Text);
        foreach(var pair in links){
            pair.Value.Selected=pair.Key==page||pair.Key=="books"&&library;
            pair.Value.Invalidate();
        }
        Invalidate();
    }

    private void ShowNotice(string text,bool error=false)
    {
        notice.Visible=true;notice.BringToFront();message.Text=text;retry.Visible=error;
    }

    private void ToggleSize()
    {
        MaximizedBounds=Screen.FromHandle(Handle).WorkingArea;
        WindowState=WindowState==FormWindowState.Maximized?FormWindowState.Normal:FormWindowState.Maximized;
    }

    protected override void WndProc(ref Message m)
    {
        const int Hit=0x84,DoubleTap=0xA3,Caption=2;
        if(m.Msg==DoubleTap && m.WParam==Caption){ToggleSize();return;}
        base.WndProc(ref m);
        if(m.Msg!=Hit||m.Result!=1)return;
        var point=PointToClient(new Point((short)m.LParam.ToInt64(),(short)(m.LParam.ToInt64()>>16)));
        if(WindowState==FormWindowState.Normal){
            int x=point.X<5?0:point.X>=Width-5?2:1;
            int y=point.Y<5?0:point.Y>=Height-5?2:1;
            int hit=(y*3+x) switch{0=>13,1=>12,2=>14,3=>10,5=>11,6=>16,7=>15,8=>17,_=>0};
            if(hit!=0){m.Result=hit;return;}
        }
        if(point.Y<Padding.Top)m.Result=Caption;
    }

    protected override bool ProcessCmdKey(ref Message message,Keys key)
    {
        switch(key){
            case Keys.Control|Keys.N: OpenChatAction("new");return true;
            case Keys.Control|Keys.H: OpenChatAction("history");return true;
            case Keys.Control|Keys.K: SelectPage("shelf");return true;
            case Keys.Alt|Keys.Left: GoBack();return true;
            default:return base.ProcessCmdKey(ref message,key);
        }
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing&&!IsDisposed){revision++;files.Dispose();hints.Dispose();micPoll.Dispose();}
        base.Dispose(disposing);
    }
}
internal sealed class NightColors:ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground=>Studio.Surface;
    public override Color MenuItemSelected=>Studio.Line;
    public override Color MenuItemBorder=>Studio.Line;
    public override Color MenuBorder=>Studio.Line;
}
