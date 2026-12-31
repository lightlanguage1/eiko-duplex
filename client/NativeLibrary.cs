using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>Native searchable split reader. Search lists scale with matched records only.</summary>
internal sealed partial class NativeLibrary : UserControl
{
    private record Entry(string Title,string Meta,string Text="",int Number=0,int Page=1,string Topic="");
    private static readonly Color Accent=Color.FromArgb(255,97,61), Ink=Color.FromArgb(244,241,235),
        Quiet=Color.FromArgb(170,169,175), Fog=Color.FromArgb(27,28,32),
        Paper=Color.FromArgb(16,17,19), Rule=Color.FromArgb(51,51,55);
    private static readonly HttpClient Client=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false})
        {BaseAddress=new Uri(WorkspacePaths.Library+"library/"),Timeout=TimeSpan.FromMinutes(10)};
    private static string Root=>Path.Combine(WorkspacePaths.Project,"research_map");
    private readonly string section;
    private readonly Action<int,int> pin;
    private readonly List<Entry> catalog=[];
    private readonly Dictionary<string,string> topics=new(){{"README","阅读指南"}};
    private readonly TextBox query=new(){BackColor=Fog,ForeColor=Ink,BorderStyle=BorderStyle.None,MaxLength=400,Dock=DockStyle.Fill};
    private readonly ListBox rows=new(){BorderStyle=BorderStyle.None,DrawMode=DrawMode.OwnerDrawFixed,
        IntegralHeight=false,ItemHeight=84,Dock=DockStyle.Fill,BackColor=Paper,ForeColor=Ink,DisplayMember="Title"};
    private readonly ComboBox scope=Selector(),mode=Selector();
    private readonly StudioScroll articleHost;
    private readonly RichTextBox article=new(){ReadOnly=true,BorderStyle=BorderStyle.None,Dock=DockStyle.Fill,
        BackColor=Paper,ForeColor=Ink,DetectUrls=false,ScrollBars=RichTextBoxScrollBars.Both};
    private readonly Label caption=new(){Dock=DockStyle.Top,Height=38,ForeColor=Quiet,AutoEllipsis=true};
    private readonly FlowLayoutPanel actions=new(){Dock=DockStyle.Bottom,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(0,7,0,1),WrapContents=true};
    private readonly Panel viewer=new(){Dock=DockStyle.Fill,AutoScroll=true,Visible=false,BackColor=Fog};
    private readonly PictureBox picture=new(){SizeMode=PictureBoxSizeMode.StretchImage};
    private static readonly string[] Types=["all","pdf","paper","code","case","reading","project","guide","note","journal","manual","record","license"];
    private static readonly string[] Modes=["all","title","symbols","pages"];
    private int searchId,readId;
    private bool restoring;
    private readonly SplitContainer indexPane=new(){Dock=DockStyle.Fill,Size=new Size(985,550),
        SplitterDistance=246,Panel1MinSize=100,Panel2MinSize=136,SplitterWidth=1,FixedPanel=FixedPanel.Panel1};
    private readonly SplitContainer readingPane=new(){Dock=DockStyle.Fill,Size=new Size(980,550),
        SplitterDistance=612,Panel1MinSize=128,Panel2MinSize=128,SplitterWidth=1,FixedPanel=FixedPanel.Panel2};
    private readonly Button showIndex=Command("收起目录",()=>{});
    private readonly Button showMargin=Command("随文讨论",()=>{});
    private readonly MarginConversation margin=new();
    private Control searchbar=null!;
    internal bool Ready{get;private set;}
    internal event Action<int,int,string>? DocumentOpened;
    private bool IsNarrow=>Width<ScaleUnit(820);
    private int ScaleUnit(int unit)=>unit*DeviceDpi/96;
    private enum ReadingLayout{Index,Page,Discussion}
    private ReadingLayout layout=ReadingLayout.Index;
    private string resultsTitle="",pageTitle="";
    private bool narrow;
    private readonly TableLayoutPanel searchStrip=new(){Dock=DockStyle.Top,ColumnCount=5,RowCount=1};
    private readonly Button findButton;
    private readonly Button? extraButton;

    internal NativeLibrary(string page,Action<int,int> pinDocument)
    {
        section=page; pin=pinDocument;
        Size=new Size(930,650);
        Font=new Font("Microsoft YaHei UI",10); ForeColor=Ink; BackColor=Paper;
        Padding=new Padding(20,10,20,12);
        findButton=Command("查找",async ()=>await Guard(Search),true);
        extraButton=page switch{
            "shelf"=>Command("导入 PDF",async ()=>await Guard(ImportPapers)),
            "journal"=>Command("新增记录",NewLog),
            _=>null
        };
        searchbar=MakeSearch();
        indexPane.BackColor=readingPane.BackColor=Rule;
        indexPane.Panel1.BackColor=indexPane.Panel2.BackColor=Paper;
        readingPane.Panel1.BackColor=readingPane.Panel2.BackColor=Paper;
        indexPane.Panel1.Padding=new Padding(0,0,13,0);
        indexPane.Panel2.Padding=new Padding(20,2,15,0);
        BuildSurfaces();
        articleHost=StudioScroll.Attach(article);
        viewer.Controls.Add(picture);
        viewer.Resize+=(_,_)=>FitPaper();
        Controls.AddRange([readingPane,ReaderBar(),searchbar]);
        BindMotion();
        BindReader();
        LibraryMenuRenderer.DarkScrollbars(rows,viewer);
        Resize+=(_,_)=>{if(narrow!=IsNarrow)ArrangeReader();};
        ArrangeReader();
    }

    private void BindReader()
    {
        article.HideSelection=false;
        BindHighlights();
        article.SelectionChanged+=(_,_)=>{if(article.Visible)margin.SelectExcerpt(article.SelectedText);};
        rows.DrawItem+=DrawEntry;
        rows.SelectedIndexChanged+=async (_,_)=>{
            if(IsNarrow||restoring||Control.MouseButtons==MouseButtons.Left||rows.SelectedItem is not Entry row)return;
            await Guard(()=>ShowEntry(row,false));
        };
        rows.MouseClick+=(_,args)=>{
            if(args.Button!=MouseButtons.Left||rows.IndexFromPoint(args.Location)<0)return;
            if(IsNarrow)OpenSelection();
            else if(rows.SelectedItem is Entry row)_=Guard(()=>ShowEntry(row,true));
        };
        rows.KeyDown+=(_,args)=>{if(args.KeyCode==Keys.Enter){args.Handled=true;OpenSelection();}};
        rows.DoubleClick+=(_,_)=>{if(!IsNarrow)ToggleDiscussion(true);};
        query.KeyDown+=async (_,args)=>{if(args.KeyCode==Keys.Enter){args.SuppressKeyPress=true;await Guard(Search);}};
        showIndex.Click+=(_,_)=>ToggleIndex(layout!=ReadingLayout.Index);
        showMargin.Click+=(_,_)=>ToggleDiscussion(layout!=ReadingLayout.Discussion);
        margin.CloseRequested+=()=>ToggleDiscussion(false);
        margin.OpenRequested+=(number,page)=>_ = Guard(()=>OpenDocumentAsync(number,page));
    }

    private Control ReaderBar()
    {
        var bar=new Panel{Dock=DockStyle.Top,Height=48,Padding=new Padding(0,1,0,8)};
        caption.TextAlign=ContentAlignment.MiddleLeft;
        caption.Padding=new Padding(12,0,5,0);caption.Dock=DockStyle.Fill;
        showIndex.Dock=DockStyle.Left;showMargin.Dock=DockStyle.Right;
        bar.Controls.AddRange([caption,showIndex,showMargin]);
        return bar;
    }

    private void OpenSelection()
    {
        if(rows.SelectedItem is not Entry row)return;
        ToggleIndex(false);
        _=Guard(()=>ShowEntry(row,true));
    }

    internal async Task OpenDocumentAsync(int number,int page)
    {
        if(number<=0||page<=0)throw new ArgumentOutOfRangeException(nameof(number),"文档和页码必须为正数");
        ++searchId;
        ToggleIndex(false);
        await ReadPage(number,page,true);
    }

    private void ToggleIndex(bool show)
    {
        ChooseLayout(show?ReadingLayout.Index:ReadingLayout.Page);
        if(show)query.Focus();
    }

    private void ToggleDiscussion(bool show)
    {
        ChooseLayout(show?ReadingLayout.Discussion:ReadingLayout.Page);
    }

    private void ArrangeReader()
    {
        narrow=IsNarrow;
        bool listing=layout==ReadingLayout.Index,discussing=layout==ReadingLayout.Discussion;
        Padding=new Padding(ScaleUnit(narrow?10:20),8,ScaleUnit(narrow?10:20),10);
        ApplySplit(indexPane,listing&&narrow,!listing);
        ApplySplit(readingPane,!discussing,discussing&&narrow);
        if(discussing&&!narrow)readingPane.SplitterDistance=(int)(readingPane.Width*.62);
        searchbar.Visible=listing;
        showIndex.Visible=!(listing&&narrow);
        showMargin.Visible=!(listing&&narrow);
        showIndex.Text=listing?"收起目录":narrow?"返回目录":"资料目录";
        showMargin.Text=discussing?"返回原文":"随文讨论";
        caption.Text=listing?resultsTitle:pageTitle;
        caption.ForeColor=Quiet;
        indexPane.Panel1.Padding=listing&&!narrow?new Padding(0,0,ScaleUnit(13),0):Padding.Empty;
        indexPane.Panel2.Padding=listing&&!narrow?new Padding(ScaleUnit(20),2,0,0):Padding.Empty;
        ArrangeSearch();
    }

    private static void ApplySplit(SplitContainer container,bool leftOnly,bool rightOnly)
    {
        if(!leftOnly)container.Panel2Collapsed=false;
        if(!rightOnly)container.Panel1Collapsed=false;
        if(leftOnly)container.Panel2Collapsed=true;
        if(rightOnly)container.Panel1Collapsed=true;
    }

    private void ArrangeSearch()
    {
        var sizes=narrow?new[]{100,0,0,65,0}:new[]{130,0,section=="shelf"?110:0,86,section=="home"?0:122};
        for(int i=0;i<sizes.Length;i++){
            if(i!=1)searchStrip.ColumnStyles[i].Width=ScaleUnit(sizes[i]);
        }
        searchStrip.Height=ScaleUnit(narrow&&extraButton!=null?92:49);
        if(extraButton==null)return;
        searchStrip.SuspendLayout();
        searchStrip.RowCount=2;
        searchStrip.SetCellPosition(extraButton,new TableLayoutPanelCellPosition(narrow?1:4,narrow?1:0));
        if(section=="shelf")searchStrip.SetCellPosition(mode,new TableLayoutPanelCellPosition(narrow?0:2,narrow?1:0));
        if(!narrow)searchStrip.RowCount=1;
        searchStrip.ResumeLayout();
    }

    private static ComboBox Selector()=>new StudioPicker{BackColor=Fog,ForeColor=Ink,DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,Dock=DockStyle.Fill};

    private static Button Command(string text,Action press,bool primary=false)
    {
        var button=new StudioButton{Text=text,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            Padding=new Padding(8,2,8,2),FlatStyle=FlatStyle.Flat,BackColor=primary?Accent:Fog,
            ForeColor=primary?Paper:Ink,Cursor=Cursors.Hand};
        button.FlatAppearance.BorderSize=0;
        button.Click+=(_,_)=>press();
        return button;
    }

    private Control MakeSearch()
    {
        query.PlaceholderText=section=="shelf"?"关键词、函数名或 #598/2":"查找标题和正文";
        var bar=searchStrip;
        bar.RowStyles.Add(new RowStyle(SizeType.Absolute,ScaleUnit(44)));
        foreach(int width in new[]{130,0,section=="shelf"?110:0,86,section=="home"?0:122})
            bar.ColumnStyles.Add(width==0 && bar.ColumnStyles.Count==1?
                new ColumnStyle(SizeType.Percent,100):new ColumnStyle(SizeType.Absolute,width));
        scope.Items.AddRange(section switch{
          "home"=>new object[]{"全部内容","专题","深读","论文研读","Agent 架构"},
          "journal"=>new object[]{"全部专题"},
          _=>new object[]{"全部资料","PDF 原件","论文及文本","算子源码","算子实测","论文笔记","项目实测","深读专题","中文笔记","研究日志","文档配置","本地记录","许可声明"}});
        mode.Items.AddRange(["综合","标题与路径","函数或类","全文片段"]);
        mode.SelectedIndex=scope.SelectedIndex=0;
        bar.Controls.Add(scope,0,0);var input=new StudioFrame{BackColor=Fog,ForeColor=Ink,Dock=DockStyle.Top,Height=36,Padding=new Padding(12,7,12,3)};
        input.Controls.Add(query);bar.Controls.Add(input,1,0);
        if(section=="shelf")bar.Controls.Add(mode,2,0);
        bar.Controls.Add(findButton,3,0);
        if(extraButton!=null)bar.Controls.Add(extraButton,4,0);
        return bar;
    }

    private void DrawEntry(object? sender,DrawItemEventArgs args)
    {
        if(args.Index<0||args.Index>=rows.Items.Count)return;
        var row=(Entry)rows.Items[args.Index];
        bool active=args.State.HasFlag(DrawItemState.Selected);
        using var fill=new SolidBrush(EntrySurface(args.Index,active));
        using var paper=new SolidBrush(Paper);
        args.Graphics.FillRectangle(paper,args.Bounds);
        args.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var path=StudioFrame.Shape(args.Bounds.Width,args.Bounds.Height-4,12);
        using var offset=new System.Drawing.Drawing2D.Matrix();
        offset.Translate(args.Bounds.X,args.Bounds.Y+2);
        path.Transform(offset);args.Graphics.FillPath(fill,path);
        if(active){
            using var stripe=new SolidBrush(Accent);
            double progress=args.Index==chosen?choiceProgress:1;
            int height=(int)Math.Round(args.Bounds.Height*(0.12+0.5*progress));
            args.Graphics.FillRectangle(stripe,args.Bounds.X,args.Bounds.Y+(args.Bounds.Height-height)/2,3,height);
        }
        var area=Rectangle.Inflate(args.Bounds,-13,-7);
        area.Offset((int)Math.Round(ScaleUnit(3)*HoverLevel(args.Index)),0);
        var meta=new Rectangle(area.X,area.Y,area.Width,Font.Height);
        const TextFormatFlags flags=TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis;
        using var small=new Font(Font.FontFamily,8.5f);
        TextRenderer.DrawText(args.Graphics,row.Meta,small,meta,active?Accent:Quiet,flags|TextFormatFlags.SingleLine);
        area.Y+=Font.Height;
        area.Height=Math.Min(area.Height-Font.Height,Font.Height*2+2);
        TextRenderer.DrawText(args.Graphics,row.Title,Font,area,Ink,
            flags|TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl);
    }

    internal async Task LoadAsync()
    {
        var registry=JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Root,"cases","index.json")))!.AsObject();
        foreach(var pair in registry)topics[pair.Key]=pair.Value![0]!.ToString();
        if(section=="home"){
            var documents=await Client.GetFromJsonAsync<JsonObject>("search?scope=note&limit=50");
            var numbers=documents!["results"]!.AsArray().GroupBy(row=>row!["source"]!.ToString())
                .ToDictionary(group=>group.Key,group=>(int)group.First()!["number"]!);
            catalog.AddRange(await Task.Run(()=>ReadTopics(numbers)));
        }
        if(section=="journal"){scope.Items.AddRange(topics.Values.ToArray());await GetJournal();}
        await Search();
        scope.SelectedIndexChanged+=async (_,_)=>await Guard(Search);
        mode.SelectedIndexChanged+=async (_,_)=>await Guard(Search);
        Ready=true;
    }

    private async Task Guard(Func<Task> action)
    {
        try{await action();}
        catch(Exception error){if(!IsDisposed){caption.Text="未完成  ·  "+error.Message;caption.ForeColor=Accent;}}
    }

    private async Task Search()
    {
        if(layout!=ReadingLayout.Index)ToggleIndex(true);
        int ticket=++searchId;
        var term=query.Text.Trim();
        var target=Regex.Match(term,@"^#(\d+)(?:[/:](\d+))?$");
        if(section=="shelf"&&target.Success){
            await OpenDocumentAsync(int.Parse(target.Groups[1].Value),target.Groups[2].Success?int.Parse(target.Groups[2].Value):1);return;}
        caption.ForeColor=Quiet;caption.Text="正在查找本机资料…";
        var hits=section=="shelf"?await Lookup(term,Types[scope.SelectedIndex],Modes[mode.SelectedIndex]):Filter(term);
        if(ticket!=searchId||IsDisposed)return;
        ++readId;ResetArticle();
        hovered=leaving=-1;
        rows.BeginUpdate();rows.Items.Clear();rows.Items.AddRange(hits);rows.EndUpdate();
        caption.Text=resultsTitle=section=="shelf"?$"本地资料   /   {hits.Length} 条结果   ·   最多显示 50 条":$"当前显示  {hits.Length}   /   共 {catalog.Count} 条";
        if(hits.Length>0){
            if(Ready)listSlide.Reveal(-1);
            restoring=true;try{rows.SelectedIndex=0;}finally{restoring=false;}
            if(!IsNarrow)await ShowEntry(hits[0]);
        }
        else {article.Text="没有找到相关条目，试试更短的关键词。";margin.Bind(null);}
    }

    private Entry[] Filter(string term)
    {
        string[] words=term.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        return catalog.Where(row=>(scope.SelectedIndex==0||scope.Text==row.Topic)
            && words.All(word=>(row.Title+row.Meta+row.Text).Contains(word,StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    private static async Task<Entry[]> Lookup(string term,string kind,string searchMode)
    {
        var path=$"search?q={Uri.EscapeDataString(term)}&limit=50&scope={kind}&mode={searchMode}";
        var hits=(await Client.GetFromJsonAsync<JsonObject>(path))!["results"]!.AsArray();
        return hits.Select(row=>new Entry(row!["title"]!.ToString(),
            $"{row["kind"]}    /    #{row["number"]} · {row["page"]}    {row["symbol"]}","",
            (int)row["number"]!,(int)row["page"]!)).ToArray();
    }
}

/// <summary>Keep local document actions and Windows scrollbars legible in dark mode.</summary>
internal sealed class LibraryMenuRenderer:ToolStripRenderer
{
    [System.Runtime.InteropServices.DllImport("uxtheme.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window,string name,string? classes);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);

    internal static void DarkTitle(Form form)
    {
        const int UseImmersiveDarkMode=20;
        if(SystemInformation.IsMenuAnimationEnabled&&!SystemInformation.HighContrast){
            form.Opacity=.72;
            var reveal=new StudioMotion(form,amount=>form.Opacity=.72+.28*amount);
            form.Shown+=(_,_)=>reveal.Go(1,155);
        }
        form.HandleCreated+=(_,_)=>{
            int dark=1;
            DwmSetWindowAttribute(form.Handle,UseImmersiveDarkMode,ref dark,sizeof(int));
        };
    }

    internal static void DarkScrollbars(params Control[] targets)
    {
        foreach(var target in targets){
            target.HandleCreated+=(_,_)=>SetWindowTheme(target.Handle,"DarkMode_Explorer",null);
            if(target.IsHandleCreated)SetWindowTheme(target.Handle,"DarkMode_Explorer",null);
        }
    }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs args)
        =>args.Graphics.Clear(Color.FromArgb(27,28,32));

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs args)
    {
        using var border=new Pen(Color.FromArgb(51,51,55));
        args.Graphics.DrawRectangle(border,0,0,args.ToolStrip.Width-1,args.ToolStrip.Height-1);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs args)
    {
        if(!args.Item.Selected)return;
        using var fill=new SolidBrush(Color.FromArgb(61,41,35));
        args.Graphics.FillRectangle(fill,0,0,args.Item.Width,args.Item.Height);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs args)
    {
        args.TextColor=args.Item.Selected?Color.FromArgb(255,117,87):Color.FromArgb(244,241,235);
        base.OnRenderItemText(args);
    }
}
