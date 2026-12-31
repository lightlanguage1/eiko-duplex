using System.Text.Json.Nodes;
using System.Net.Http.Json;

internal sealed partial class NativeChat : UserControl
{
    private static readonly Color Ink=Studio.Text,Accent=Studio.Orange,Fog=Studio.Surface,Muted=Studio.Quiet;
    private readonly ComboBox models=Picker(225),windows=Picker(92),style=Picker(84),library=Picker(127);
    private readonly Label status=new(){Height=26,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,ForeColor=Muted};
    private readonly StudioScroll chatBody;
    private readonly RichTextBox transcript=new(){ReadOnly=true,BorderStyle=BorderStyle.None,BackColor=Studio.Black,
        DetectUrls=false,HideSelection=false,Font=new(Studio.Face,12),ScrollBars=RichTextBoxScrollBars.Vertical,AccessibleName="对话正文"};
    private readonly PromptEditor draft=new(){BorderStyle=BorderStyle.None,Multiline=true,AccessibleName="输入消息",
        PlaceholderText="",Font=new(Studio.Face,12),MaxLength=0,BackColor=Fog,ForeColor=Ink};
    private readonly Button quickLoad=Chip("启动模型",98);
    private readonly Button load=Chip("启动模型",104,true),send=Chip("↑",42,true),
        history=Chip("历史会话",94),fresh=Chip("新对话",81),attachment=Chip("＋",38),settings=Chip("设置",65),
        reference=Chip("引用资料",83),voice=Chip("\uE720",38),modelMenu=Chip("选择模型",186);
    private readonly Button drawer=Chip("实验",70),papers=Chip("论文",70),hidePanel=Chip("收起",65),photoLog=Chip("图片记录",98);
    private readonly FlowLayoutPanel thumbnails=new(){Height=54,Visible=false,WrapContents=false,AutoScroll=true};
    private readonly StudioMotion menuMotion;
    private bool menuOpen;
    private readonly StudioFrame composer=new(),modelPanel=new(){Visible=false,Padding=new Padding(11)};
    private readonly RecentList recent=new();
    private readonly StartThread startThread=new();
    internal readonly LandingHero hero=new();
    private readonly Label subject=new(){AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,ForeColor=Ink,Font=new(Studio.Face,13,FontStyle.Bold)};
    private readonly System.Windows.Forms.Timer polling=new(){Interval=1600},autosave=new(){Interval=850};
    private readonly ToolTip tips=new();
    private readonly Action browse;
    private bool landing=true;
    private string panel="";
    private readonly ReplayNote observation=new();
    internal void ShowObservation(NativeExperimentPreview view)=>observation.SetSample(view);
    private string title="";
    internal event Action<string>? Navigate;
    internal event Action? PresentationChanged;
    internal bool Ready=>models.Items.Count>0 && snapshot!=null;
    internal string CurrentTitle=>string.IsNullOrWhiteSpace(title)?"新对话":title;
    internal int RecordCount=>recent.Entries.Count;

    internal NativeChat(Action openShelf,Action talk)
    {
        menuMotion=new(this,_=>PlaceMenu());
        browse=openShelf;
        Dock=DockStyle.Fill;BackColor=Studio.Black;ForeColor=Ink;
        Font=new(Studio.Face,10);DoubleBuffered=true;
        Controls.AddRange([hero,recent,transcript,composer,status,subject,drawer,papers,hidePanel,modelPanel,observation]);
        chatBody=StudioScroll.Attach(transcript);
        Controls.Add(startThread);
        startThread.Selected+=key=>Navigate?.Invoke(key);
        composer.Controls.AddRange([draft,thumbnails,attachment,reference,voice,modelMenu,quickLoad,send]);
        modelPanel.BringToFront();
        draft.Hint="输入问题、引用本地资料，或粘贴图片…";
        BuildMenu();ConfigureActions(talk);WireEvents();
        Resize+=(_,_)=>Arrange();
        thumbnails.VisibleChanged+=(_,_)=>Arrange();
        recent.Open+=OpenRecord;recent.More+=()=>Navigate?.Invoke("history");
        hero.Resume+=()=>OpenRecord(recent.Entries.FirstOrDefault(entry=>entry.Type=="实验"));
        hero.Review+=()=>Navigate?.Invoke("bench-history");
        hero.Talk+=talk;
        hero.AccessibleName="个人空间 · 继续研究";
        recent.AccessibleName="最近打开";
        Arrange();
    }

    private static ComboBox Picker(int width)=>new StudioPicker{Width=width,Margin=new Padding(0,2,8,0)};
    private static Button Chip(string label,int width,bool primary=false)
    {
        var button=new StudioButton{Text=label,Width=width,Height=36,Margin=new Padding(0,2,6,2),
            ForeColor=primary?Studio.Black:Ink,BackColor=primary?Accent:Fog,FlatStyle=FlatStyle.Flat,
            Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
        button.FlatAppearance.BorderSize=0;
        return button;
    }

    private void BuildMenu()
    {
        style.Items.AddRange(["简洁","标准","展开","深入"]);style.SelectedIndex=2;
        library.Items.AddRange(["自动查库","仅用资料","工具检索","关闭查库"]);library.SelectedIndex=0;
        var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=46,WrapContents=true};
        top.Controls.AddRange([models,windows,load]);
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=true};
        bottom.Controls.AddRange([library,style,settings,photoLog,history,fresh]);
        modelPanel.Controls.AddRange([bottom,top]);
        top.Resize+=(_,_)=>{
            top.Height=top.Width<U(442)?U(83):U(46);
            models.Width=Math.Max(U(118),Math.Min(top.Width-U(114),U(213)));
        };
        photoLog.Visible=false;
        photoLog.Click+=async (_,_)=>await Run(ShowPhotos);
        modelMenu.Click+=(_,_)=>ToggleModelMenu(!menuOpen);
        foreach(var control in new Control[]{this,draft,transcript,hero,recent})control.MouseDown+=(_,_)=>ToggleModelMenu(false);
    }

    private void ConfigureActions(Action talk)
    {
        voice.Font=new("Segoe MDL2 Assets",15);
        attachment.Font=new(Studio.Face,16);
        send.Font=new("Segoe UI",16,FontStyle.Bold);
        foreach(var pair in new[]{(voice,"语音对话"),(send,"发送或停止"),(attachment,"添加图片"),(modelMenu,"切换模型、上下文及回答设置")}){
            tips.SetToolTip(pair.Item1,pair.Item2);pair.Item1.AccessibleName=pair.Item2;
        }
        voice.Click+=(_,_)=>talk();
        drawer.Click+=(_,_)=>Navigate?.Invoke("experiment");
        papers.Click+=(_,_)=>Navigate?.Invoke("paper");
        hidePanel.Click+=(_,_)=>Navigate?.Invoke("close");
        AllowDrop=draft.AllowDrop=true;
        foreach(var target in new Control[]{this,draft}){
            target.DragEnter+=(_,e)=>e.Effect=e.Data?.GetDataPresent(DataFormats.FileDrop)==true?DragDropEffects.Copy:DragDropEffects.None;
            target.DragDrop+=async (_,e)=>{if(e.Data?.GetData(DataFormats.FileDrop) is string[] files)await Run(()=>DropPictures(files));};
        }
    }

    internal void SetMicrophone(bool mic){hero.Listening=mic;}

    internal void UpdateDrawer(string key)
    {
        panel=key;Arrange();
    }

    internal async Task ShowSurface(bool home)
    {
        landing=home;ToggleModelMenu(false);Arrange();
        if(home)await RefreshRecent();
    }

    private int U(int value)=>(int)Math.Round(value*DeviceDpi/96d);
    private void Arrange()
    {
        if(Width<150||Height<240)return;
        int inset=landing?0:DrawerSpace;
        int available=Width-inset;
        bool showMain=available>=U(360);
        bool playback=!landing&&panel=="experiment"&&stop==null;
        bool empty=!landing&&!playback&&stop==null&&turns.Count==0;
        hero.Visible=recent.Visible=landing;
        observation.Visible=showMain&&playback;
        chatBody.Visible=showMain&&!landing&&!playback&&!empty;
        subject.Visible=drawer.Visible=papers.Visible=showMain&&!landing&&!empty;
        hidePanel.Visible=showMain&&!landing&&!empty&&panel!="";
        status.Visible=composer.Visible=showMain;
        startThread.Visible=showMain&&empty&&!menuOpen;
        if(!showMain)return;
        int side=landing?Math.Max(U(28),Width/16):Math.Max(U(18),(available-U(empty?770:935))/2);
        int width=available-2*side;
        int field=U(138)+(images.Count>0?U(52):0);
        int top=landing?Math.Max(U(190),Math.Min((int)(Height*.47),Height-field-U(186))):Height-field-U(47);
        if(empty)top=Math.Max(U(116),(Height-field)/2);
        LayoutSurface(inset+side,width,field,top);
    }

    private void LayoutSurface(int side,int width,int field,int top)
    {
        hero.SetBounds(side,0,width,Math.Max(0,top));
        recent.SetBounds(side,top+field+U(34),width,Math.Max(0,Height-top-field-U(45)));
        composer.SetBounds(side,top,width,field);
        startThread.SetBounds(side,top-U(95),width,U(82));
        observation.SetBounds(side,U(67),width,Math.Max(20,top-U(86)));
        status.SetBounds(side+U(5),top+field+U(2),width-U(10),U(26));
        PlaceHeader(side,width);
        chatBody.SetBounds(side,U(69),width,Math.Max(20,top-U(83)));
        PlaceEditor(width,field);
        startThread.PlaceButtons(width);
        PlaceMenu();
    }

    private void PlaceMenu()
    {
        int width=Math.Min(composer.Width,U(492));
        int height=width<U(455)?U(193):U(151);
        int y=Math.Max(0,composer.Top-height-U(6))+(int)Math.Round(U(18)*(1-menuMotion.Value));
        modelPanel.SetBounds(composer.Left,y,width,height);
    }

    internal void ToggleModelMenu(bool show)
    {
        if(show==menuOpen)return;
        menuOpen=show;
        if(show){startThread.Hide();modelPanel.Show();modelPanel.BringToFront();}
        menuMotion.Go(show?1:0,show?170:110,()=>{if(!menuOpen){modelPanel.Hide();Arrange();}});
    }

    protected override bool ProcessCmdKey(ref Message msg,Keys key)
    {
        if(key==Keys.Escape&&menuOpen){ToggleModelMenu(false);draft.Focus();return true;}
        if(key==Keys.Escape&&panel!=""&&!ThreadDrawerOpen){Navigate?.Invoke("close");return true;}
        return base.ProcessCmdKey(ref msg,key);
    }

    private void PlaceHeader(int left,int width)
    {
        int end=left+width;
        hidePanel.SetBounds(end-U(65),U(16),U(65),U(34));
        if(panel!="")end-=U(71);
        papers.SetBounds(end-U(66),U(16),U(66),U(34));
        drawer.SetBounds(end-U(139),U(16),U(66),U(34));
        subject.SetBounds(left,U(10),Math.Max(10,end-left-U(148)),U(44));
        subject.Text=observation.Visible?"多轮记忆验证   /   历史回放":CurrentTitle;
        drawer.BackColor=panel=="experiment"?Accent:Fog;
        papers.BackColor=panel=="paper"?Accent:Fog;
    }

    private void PlaceEditor(int width,int field)
    {
        int baseline=field-U(59),shift=images.Count>0?U(54):0;
        thumbnails.SetBounds(U(19),U(9),width-U(38),U(52));
        draft.SetBounds(U(21),U(18)+shift,width-U(42),Math.Max(20,baseline-U(25)-shift));
        attachment.SetBounds(U(10),baseline,U(36),U(40));
        reference.SetBounds(U(49),baseline,U(83),U(40));
        modelMenu.SetBounds(U(136),baseline,Math.Max(U(60),Math.Min(width-U(242),U(246))),U(40));
        quickLoad.SetBounds(modelMenu.Right+U(6),baseline+U(3),U(98),U(34));
        RefreshShortcut();
        voice.SetBounds(width-U(102),baseline,U(39),U(40));
        send.SetBounds(width-U(59),baseline-U(1),U(43),U(43));
    }

    private void RefreshShortcut()
    {
        quickLoad.Visible=snapshot!=null&&snapshot["active"]==null&&!Loading&&models.SelectedIndex>=0
            &&quickLoad.Right+U(111)<composer.Width;
        quickLoad.Enabled=load.Enabled;
    }

    internal void InvokeAction(string key)
    {
        ToggleModelMenu(false);
        if(key=="history")_ =Run(ShowThreads);
        if(key=="new"){CloseThreads();Navigate?.Invoke("close");_ =Run(NewThread);}
        if(key=="settings")EditSettings();
    }

    private async Task NewThread()
    {
        await SaveDraft();Restore(new());draft.Focus();
    }

    private async Task SendMessage()
    {
        if(stop!=null){stop.Cancel();return;}
        if(!Loaded){ToggleModelMenu(true);load.Focus();return;}
        if(string.IsNullOrWhiteSpace(draft.Text)&&images.Count==0)return;
        if(title.Length==0)title=draft.Text.Split('\n')[0].Trim();
        Navigate?.Invoke(panel=="experiment"?"close":"chat");await Run(Generate);
    }

    private void WireEvents()
    {
        models.SelectedIndexChanged+=(_,_)=>ChooseModel();
        windows.SelectedIndexChanged+=(_,_)=>Describe();
        history.Click+=(_,_)=>Navigate?.Invoke("history");
        fresh.Click+=async (_,_)=>await Run(NewThread);
        settings.Click+=(_,_)=>EditSettings();
        quickLoad.Visible=false;
        quickLoad.Click+=async (_,_)=>{
            if(load.Enabled&&!Loaded&&!Loading&&snapshot?["active"]==null)await Run(ChangeModel);
        };
        load.Click+=async (_,_)=>await Run(ChangeModel);
        reference.Click+=(_,_)=>BrowseReference();
        attachment.Click+=async (_,_)=>await Run(AddPictures);
        send.Click+=async (_,_)=>await SendMessage();
        draft.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Enter&&!e.Shift&&!e.Control){e.SuppressKeyPress=true;send.PerformClick();}
            if(e.Control&&e.KeyCode==Keys.V&&Clipboard.ContainsImage()){
                e.SuppressKeyPress=true;_ = Run(PasteImage);
            }
        };
        draft.TextChanged+=(_,_)=>{Schedule();hero.Active=draft.TextLength>0;};
        polling.Tick+=async (_,_)=>{if(!working&&Visible&&!syncing)await RefreshStatus();};
        autosave.Tick+=async (_,_)=>await AutoSave();
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing){polling.Dispose();autosave.Dispose();stop?.Cancel();tips.Dispose();ClearPreviews();}
        base.Dispose(disposing);
    }
}
