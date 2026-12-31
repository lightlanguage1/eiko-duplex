using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;

/// <summary>Native research console. Only active panels poll the loopback gateway. O(events + measurements).</summary>
internal sealed partial class NativeBench : UserControl
{
    private static readonly Color Ink=Color.FromArgb(244,241,235), Accent=Color.FromArgb(255,97,61);
    private static readonly Color Gray=Color.FromArgb(170,169,175), Mist=Color.FromArgb(27,28,32);
    private static readonly HttpClient Api=new(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){
        BaseAddress=new Uri(WorkspacePaths.Bench+"api/"),Timeout=TimeSpan.FromSeconds(15)};
    private static readonly JsonSerializerOptions Pretty=new(){WriteIndented=true, Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    private static readonly string[] Titles=["对话实验","实时观察","分析与验证","训练监测","历史实验","架构画布","Cale 裁剪"];
    private readonly SurfaceTransition slide,detailSlide;
    private TabGlider tabGlider=null!;
    private readonly Panel surface=new(){Dock=DockStyle.Fill,Padding=new Padding(24,6,24,10)};
    private readonly Label note=Caption("正在读取本地实验",9,Gray);
    private readonly List<BenchTab> tabs=[];
    private readonly System.Windows.Forms.Timer timer=new(){Interval=3500};
    private readonly Dictionary<int,Panel> views=[];
    private readonly Dictionary<int,JsonNode> raw=[];
    private readonly CancellationTokenSource lifetime=new();
    private readonly HashSet<int> fetching=[];
    private int currentTab=-1;
    private bool sending;
    internal bool Ready {get;private set;}

    internal NativeBench()
    {
        slide=new(this);detailSlide=new(this);
        Dock=DockStyle.Fill;
        Font=new Font("Microsoft YaHei UI",10);
        BackColor=Color.FromArgb(16,17,19);
        ForeColor=Ink;
        Controls.Add(surface);
        Controls.Add(TabStrip());
        note.Dock=DockStyle.Bottom;
        note.Height=34;
        note.BackColor=Color.FromArgb(18,19,22);
        note.Padding=new Padding(25,0,25,0);
        note.Paint+=(_,e)=>{using var line=new Pen(Studio.Line);e.Graphics.DrawLine(line,0,0,note.Width,0);};
        Controls.Add(note);
        timer.Tick+=async(_,_)=>{if(Visible && currentTab is >=0 and <4 && IsLive(currentTab))await RefreshTab(currentTab);};
        Disposed+=(_,_)=>{timer.Dispose();lifetime.Cancel();lifetime.Dispose();frame.Image?.Dispose();};
    }

    private static Label Caption(string title,float size,Color color,bool bold=false)=>new(){
        Text=title,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,ForeColor=color,
        Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular)};

    private static Button ActionButton(string title,Action click,bool primary=false)
    {
        var button=new StudioButton{Text=title,FlatStyle=FlatStyle.Flat,AutoSize=true,MinimumSize=new Size(54,34),
            Cursor=Cursors.Hand,Padding=new Padding(8,2,8,2),Margin=new Padding(0,0,5,0),
            BackColor=primary?Accent:Mist,ForeColor=primary?Color.White:Ink};
        button.FlatAppearance.BorderSize=0;
        button.Click+=(_,_)=>click();
        return button;
    }

    private static FlowLayoutPanel Strip()=>new(){Dock=DockStyle.Top,AutoSize=true,Padding=new Padding(0,5,0,8)};
    private sealed class BenchTab:Button
    {
        private readonly StudioMotion hover,active;
        private bool chosen;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool Active{get=>chosen;set{if(chosen==value)return;chosen=value;active.Go(value?1:0,180);}}
        internal TabGlider Glider=null!;
        internal BenchTab(string title,Action click)
        {
            Text=AccessibleName=title;
            hover=new(this,_=>Invalidate());active=new(this,_=>Invalidate());
            FlatStyle=FlatStyle.Flat;Cursor=Cursors.Hand;
            DoubleBuffered=ResizeRedraw=true;
            Click+=(_,_)=>click();
        }

        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover.Go(1,125);}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover.Go(0,140);}
        protected override void OnPaint(PaintEventArgs e)
        {
            var canvas=e.Graphics;
            canvas.Clear(Parent?.BackColor??Mist);
            if(Width<22||Height<14)return;
            float scale=DeviceDpi/96f;
            var tone=StudioMotion.Mix(StudioMotion.Mix(Gray,Ink,hover.Value),Accent,active.Value);
            canvas.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var tint=new SolidBrush(Color.FromArgb((int)(18*hover.Value),255,240,220));
            canvas.FillRoundedRectangle(tint,new Rectangle(2,6,Width-4,Height-12),new Size(9,9));
            var bounds=ClientRectangle;
            bounds.Offset(0,-(int)Math.Round(hover.Value));
            Studio.Label(canvas,Text,bounds,14*scale,tone,FontStyle.Regular,TextFormatFlags.HorizontalCenter);
            Glider.Draw(canvas,this);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(canvas,ClientRectangle);
        }
    }

    private Panel TabStrip()
    {
        var bar=new Panel{Dock=DockStyle.Top,BackColor=Color.FromArgb(20,21,25),Height=54};
        tabGlider=new(bar);
        for(int i=0;i<Titles.Length;i++){
            int index=i;
            var button=new BenchTab(Titles[i],async()=>await SelectTab(index)){Name="bench-tab-"+index,Glider=tabGlider};
            tabs.Add(button);bar.Controls.Add(button);
        }
        var refresh=ActionButton("刷新",async()=>await RefreshTab(currentTab,true));
        var source=ActionButton("原始数据",()=>{if(raw.TryGetValue(currentTab,out var state))Details("原始数据",state);});
        bar.Controls.AddRange([refresh,source]);
        refresh.AutoSize=source.AutoSize=false;
        bar.Resize+=(_,_)=>PlaceTabs(bar,refresh,source);
        bar.Paint+=(_,e)=>{using var pen=new Pen(Studio.Line);e.Graphics.DrawLine(pen,0,bar.Height-1,bar.Width,bar.Height-1);};
        PlaceTabs(bar,refresh,source);
        return bar;
    }

    private void PlaceTabs(Panel bar,Button refresh,Button source)
    {
        int unit(int n)=>n*bar.DeviceDpi/96;
        if(bar.Width<=unit(280))return;
        int width=Math.Min(unit(114),(bar.Width-unit(208))/tabs.Count);
        for(int i=0;i<tabs.Count;i++)
            tabs[i].SetBounds(unit(10)+i*width,0,width,bar.Height-1);
        int top=Math.Max(0,(bar.Height-unit(32))/2);
        source.SetBounds(bar.Width-unit(115),top,unit(94),unit(32));
        refresh.SetBounds(bar.Width-unit(187),top,unit(64),unit(32));
    }

    internal async Task LoadAsync()
    {
        await SelectTab(WorkspacePaths.HasResearch?0:6);
        if(!IsDisposed)timer.Start();
    }

    internal async Task SelectTab(int index)
    {
        DismissDetails();
        int before=currentTab;
        slide.Reset();
        if(!views.TryGetValue(index,out var panel))
        {
            panel=index switch{0=>Dialogue(),1=>Observation(),2=>Analysis(),3=>Learning(),4=>History(),5=>Architecture(),6=>BuildCale(),_=>throw new ArgumentOutOfRangeException(nameof(index))};
            views[index]=panel;
            surface.Controls.Add(panel);
            if(index==0)StudioScroll.Attach(transcript);
            if(index==2)StudioScroll.Attach(analysis);
            if(index==3)StudioScroll.Attach(learning);
        }
        currentTab=index;
        tabGlider.Select(tabs[index]);
        foreach(var entry in views)entry.Value.Visible=entry.Key==index;
        foreach(var button in tabs)
        {
            button.Active=button==tabs[index];
            button.Invalidate();
        }
        panel.BringToFront();
        if(before>=0&&before!=index)slide.Enter(panel,before<index?18:-18,0);
        if(index==5 && drawing!=null){SetNote("设计草稿仅修改画布，保存到项目后生效");return;}
        await RefreshTab(index);
    }

    private void SetNote(string text,bool warning=false)
    {
        if(IsDisposed)return;
        note.ForeColor=warning?Color.Salmon:Gray;
        note.Text=text;note.AccessibleName=text;
    }

    internal static async Task<JsonArray> ReadTurns(CancellationToken token)
    {
        var turns=new JsonArray();
        long cursor=0;
        while(true){
            var record=await Api.GetFromJsonAsync<JsonObject>("chat/events?after="+cursor,token);
            if(record?["events"] is not JsonArray { Count:>0 } events)break;
            foreach(var row in events.OfType<JsonObject>())
                if(row["event"]?.ToString()=="turn_completed")turns.Add(row.DeepClone());
            if(!long.TryParse(record["cursor"]?.ToString(),out long next)||next<=cursor)break;
            cursor=next;
        }
        return turns;
    }

    private async Task<JsonNode> ReadRecord(string route)
    {
        using var response=await Api.GetAsync(route,lifetime.Token);
        if(response.StatusCode==System.Net.HttpStatusCode.NotFound)
            return new JsonObject{["unavailable"]="此实验没有可读取的记录"};
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonNode>(lifetime.Token)??throw new InvalidDataException("返回内容为空");
    }

    private bool IsLive(int index)=>!raw.TryGetValue(index,out var state) ||
        (index==0 ? state["process"]?["running"]?.ToString()=="true" : state["worker_api_available"]?.ToString()=="true");

    private async Task RefreshTab(int index,bool explicitRefresh=false)
    {
        if(index==6){AuditCale();return;}
        if(index<0 || !fetching.Add(index))return;
        if(index==5 && explicitRefresh && !DiscardChanges()){fetching.Remove(index);return;}
        if(!raw.ContainsKey(index))SetNote("正在读取"+Titles[index]+"…");
        try
        {
            var route=index switch{0=>"chat/status",4=>"history/v02",5=>"architecture-canvas",_=>"status"};
            var record=await ReadRecord(route);
            if(IsDisposed)return;
            raw[index]=record;
            switch(index)
            {
                case 0: await ShowDialogue(record); break;
                case 1: await ShowFrame(record); break;
                case 2: ShowAnalysis(record); break;
                case 3: ShowLearning(record); break;
                case 4: await ShowHistory(record); break;
                case 5: LoadDrawing(record); break;
            }
            if(currentTab==index)SetNote(index==5?"拖动模块移动位置，双击编辑。请主动保存更改。":
                $"{(index==4?"本地报告":index<4&&IsLive(index)?"实时更新":"本地快照")}     /     {DateTime.Now:HH:mm:ss}");
        }
        catch(Exception error){if(!IsDisposed && currentTab==index)SetNote("读取失败 · "+error.Message,true);}
        finally{fetching.Remove(index);}
    }

    private async Task<JsonNode> Post(string route,object request)
    {
        // The local gateway reads a fixed Content-Length and rejects chunked bodies.
        using var body=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(request,Pretty));
        body.Headers.ContentType=new("application/json");
        using var response=await Api.PostAsync(route,body,lifetime.Token);
        var packet=await response.Content.ReadFromJsonAsync<JsonNode>(lifetime.Token);
        if(!response.IsSuccessStatusCode || packet?["ok"]?.ToString()=="false")
            throw new InvalidOperationException(packet?["error"]?.ToString()??response.ReasonPhrase);
        return packet??new JsonObject();
    }

    private async Task Submit(int index,string route,object request,TextBox? input=null)
    {
        if(sending)return;
        sending=true;
        string? original=input?.Text;
        try
        {
            await Post(route,request);
            if(IsDisposed)return;
            if(input!=null && input.Text==original)input.Clear();
            await RefreshTab(index);
            SetNote("已提交到当前实验");
        }
        catch(Exception error){SetNote(error.Message,true);}
        finally{sending=false;}
    }

    private static RichTextBox Reader()=>new(){Dock=DockStyle.Fill,ReadOnly=true,BorderStyle=BorderStyle.None,
        BackColor=Color.FromArgb(16,17,19),ForeColor=Ink,Font=new Font("Microsoft YaHei UI",10.5f),DetectUrls=false,HideSelection=false};

    private Panel? detailPanel;
    private void DismissDetails()
    {
        detailSlide.Reset();
        detailPanel?.Dispose();
        detailPanel=null;
    }

    private void CloseDetails()
    {
        if(detailPanel is not {Visible:true} panel)return;
        detailSlide.Leave(panel,DismissDetails);
    }

    private void Details(string title,JsonNode? document)
    {
        DismissDetails();
        detailPanel=new Panel{Dock=DockStyle.Fill,BackColor=Color.FromArgb(16,17,19)};
        var top=new Panel{Dock=DockStyle.Top,Height=56,Padding=new Padding(0,10,0,10)};
        var caption=Caption(title,14,Ink,true);caption.Dock=DockStyle.Fill;
        var close=ActionButton("返回",CloseDetails);close.Dock=DockStyle.Right;
        top.Controls.AddRange([caption,close]);
        var reader=Reader();
        reader.Text=document?.ToJsonString(Pretty)??"暂无记录";
        reader.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;CloseDetails();}};
        detailPanel.Controls.AddRange([reader,top]);
        StudioScroll.Attach(reader);
        surface.Controls.Add(detailPanel);detailPanel.BringToFront();detailSlide.Enter(detailPanel,31,0);reader.Focus();
    }

    private static Panel Section(Control content,string title,Control? toolbar=null,Control? extra=null)
    {
        var box=new Panel{Dock=DockStyle.Fill,BackColor=Color.FromArgb(16,17,19)};
        var heading=Caption(title,16,Ink,true);
        heading.Dock=DockStyle.Top;
        heading.Height=58;
        box.Controls.Add(content);
        if(extra!=null)box.Controls.Add(extra);
        if(toolbar!=null)box.Controls.Add(toolbar);
        box.Controls.Add(heading);
        return box;
    }

    private static string TextOf(JsonNode? record,string key)=>record?[key]?.ToString()??"—";
    private static string ShowValue(JsonNode? value)=>value?.ToJsonString(Pretty)??"暂无记录";

    private static void Paragraph(RichTextBox text,string label,string content)
    {
        text.SelectionStart=text.TextLength;
        text.SelectionColor=Accent;
        using var titleFont=new Font("Microsoft YaHei UI",9.5f,FontStyle.Bold);
        text.SelectionFont=titleFont;
        text.AppendText(label+"\n");
        text.SelectionFont=text.Font;
        text.SelectionColor=Ink;
        text.AppendText(content+"\n\n");
    }

    private static void TopOf(RichTextBox reader){reader.Select(0,0);reader.ScrollToCaret();}
}
