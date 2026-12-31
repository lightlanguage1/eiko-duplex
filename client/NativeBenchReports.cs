using System.Drawing.Drawing2D;
using System.Text.Json;
using System.Text.Json.Nodes;

internal sealed partial class NativeBench
{
    private readonly ReportIndex catalog=new();
    private readonly ReportArticle article=new();
    private readonly TextBox reportFilter=new(){BorderStyle=BorderStyle.None,ForeColor=Ink,BackColor=Mist,
        PlaceholderText="搜索文件名或目录",Dock=DockStyle.Fill};
    private readonly Label quantity=Caption("",9,Gray);
    private readonly Label breadcrumb=Caption("",9,Gray);
    private readonly Panel originalPanel=new(){Dock=DockStyle.Fill,Visible=false};
    private readonly RichTextBox original=Reader();
    private readonly Dictionary<string,string> reportPaths=[];
    private readonly ToolTip reportTip=new();
    private const int MaxSlice=48000;
    private int requestId;
    private bool checking;
    private readonly Button sourceView=ActionButton("原文",()=>{});

    private Panel History()
    {
        var area=new Panel{Dock=DockStyle.Fill};
        var files=new Panel{Dock=DockStyle.Left,Width=268};
        var search=new Panel{Dock=DockStyle.Top,Height=38,BackColor=Mist,Padding=new Padding(12,8,10,5)};
        search.Controls.Add(reportFilter);
        quantity.Dock=DockStyle.Top;quantity.Height=39;
        files.Controls.AddRange([catalog,quantity,search]);
        area.Controls.AddRange([ReportBody(),files]);
        area.Resize+=(_,_)=>files.Width=Math.Clamp(area.Width/3,185,292);
        catalog.Opened+=async key=>await ReadFile(key);
        reportFilter.TextChanged+=async (_,_)=>{if(!checking)await ApplyQuery();};
        Disposed+=(_,_)=>reportTip.Dispose();
        return Section(area,"历史实验与本地报告");
    }

    private Panel ReportBody()
    {
        var column=new Panel{Dock=DockStyle.Fill,Padding=new Padding(24,0,0,0)};
        var tools=new Panel{Dock=DockStyle.Top,Height=50,Padding=new Padding(0,0,12,14)};
        var source=sourceView;
        jumpTable.Dock=DockStyle.Right;
        jumpTable.Visible=false;
        jumpTable.Click+=(_,_)=>article.NextTable();
        source.Dock=DockStyle.Right;
        source.Click+=(_,_)=>{
            originalPanel.Visible=!originalPanel.Visible;
            article.Visible=!originalPanel.Visible;
            source.Text=originalPanel.Visible?"阅读":"原文";
            jumpTable.Visible=article.Visible&&article.Tables>0;
        };
        breadcrumb.Dock=DockStyle.Fill;
        backSlice.Dock=forwardSlice.Dock=DockStyle.Right;
        backSlice.Visible=forwardSlice.Visible=false;
        backSlice.Click+=async (_,_)=>await TurnPage(-1);
        forwardSlice.Click+=async (_,_)=>await TurnPage(1);
        tools.Controls.AddRange([breadcrumb,backSlice,forwardSlice,jumpTable,source]);
        original.WordWrap=true;
        originalPanel.Controls.Add(original);
        StudioScroll.Attach(original);
        column.Controls.AddRange([article,originalPanel,tools]);
        return column;
    }

    private async Task ShowHistory(JsonNode first)
    {
        var next=await ReadRecord("history/v03");
        var root=Path.Combine(WorkspacePaths.Project,"reports");
        var paths=await Task.Run(()=>Directory.Exists(root)?new DirectoryInfo(root).EnumerateFiles("*",new EnumerationOptions{
            RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true})
            .Where(file=>file.Extension is ".md" or ".json" or ".txt").OrderByDescending(file=>file.LastWriteTimeUtc)
            .Select(file=>file.FullName).ToArray():[]);
        if(IsDisposed)return;
        raw[4]=new JsonObject{["v02"]=first.DeepClone(),["v03"]=next.DeepClone()};
        reportPaths.Clear();
        foreach(string path in paths)reportPaths[Path.GetRelativePath(root,path)]=path;
        await ApplyQuery();
    }

    private async Task ApplyQuery()
    {
        string query=reportFilter.Text.Trim();
        var rows=reportPaths.Keys.Where(key=>key.Contains(query,StringComparison.OrdinalIgnoreCase)).ToList();
        quantity.Text=$"本地报告   {rows.Count:N0}   /   {reportPaths.Count:N0}";
        if("旧版快照 v02 v03".Contains(query,StringComparison.OrdinalIgnoreCase))rows.Insert(0,"");
        var target=rows.FirstOrDefault(key=>key.Length>0)??rows.FirstOrDefault();
        catalog.Fill(rows,target);
        await ReadFile(target);
    }

    internal async Task<object> FilterReports(string filename)
    {
        checking=true;
        try{reportFilter.Text=filename;}finally{checking=false;}
        await ApplyQuery();
        return new{file=catalog.Current,tables=article.Tables,results=quantity.Text};
    }

    internal async Task<int> CheckReportAsync(string filename)
    {
        await FilterReports(filename);
        if(article.Tables==0 || catalog.Current!=filename)throw new IOException("未找到预期的 Markdown 表格");
        return article.Tables;
    }

    internal async Task CheckReportControlsAsync()
    {
        if(article.Tables==0 || original.TextLength==0)throw new IOException("缺少报告正文");
        sourceView.PerformClick();
        if(!original.Visible||article.Visible||jumpTable.Visible)throw new IOException("原文没有展开");
        sourceView.PerformClick();
        if(original.Visible||!article.Visible||!jumpTable.Visible)throw new IOException("未恢复排版");
        jumpTable.PerformClick();
        for(int i=0;i<60&&article.Animating;i++)await Task.Delay(16);
        if(article.Animating||!article.TableVisible)throw new IOException("未定位报告表格");
        article.ToTop();
        if(article.Offset!=0)throw new IOException("报告未回顶");
    }

    private async Task ReadFile(string? key)
    {
        int ticket=++requestId;
        sourcePage=0;
        breadcrumb.Text=key switch{null=>"未找到符合条件的报告",""=>"旧版快照    /    v02 · v03",_=>key};
        reportTip.SetToolTip(breadcrumb,breadcrumb.Text);
        backSlice.Visible=forwardSlice.Visible=jumpTable.Visible=false;
        article.ShowContent("正在读取…",false);original.Clear();
        try{
            var content=key switch{
                null=>"换个关键词，或清空搜索框。",
                ""=>ShowValue(raw.GetValueOrDefault(4)),
                _=>await ReadSlice(reportPaths[key],sourcePage)
            };
            if(IsDisposed || ticket!=requestId)return;
            PreviewContent(key,content);
        }
        catch(Exception error){if(!IsDisposed && ticket==requestId)SetNote("无法打开报告 · "+error.Message,true);}
    }

    private int sourcePage;
    private readonly Button jumpTable=ActionButton("表格",()=>{});
    private readonly Button backSlice=ActionButton("上一段",()=>{}),forwardSlice=ActionButton("下一段",()=>{});

    private static async Task<string> ReadSlice(string path,int page)
    {
        using var file=File.OpenText(path);
        var buffer=new char[MaxSlice+1];
        for(int i=0;i<page;i++)if(await file.ReadBlockAsync(buffer,0,MaxSlice)<MaxSlice)return "";
        int count=await file.ReadBlockAsync(buffer,0,buffer.Length);
        return new string(buffer,0,count);
    }

    private async Task TurnPage(int step)
    {
        if(catalog.Current is not string key||!reportPaths.TryGetValue(key,out var path))return;
        int target=Math.Max(0,sourcePage+step),ticket=++requestId;
        try{
            var content=await ReadSlice(path,target);
            if(IsDisposed || ticket!=requestId)return;
            sourcePage=target;
            PreviewContent(key,content);
        }
        catch(IOException error){if(!IsDisposed)SetNote(error.Message,true);}
    }

    private void PreviewContent(string? key,string content)
    {
        var more=content.Length>MaxSlice;
        if((more||sourcePage>0)&&key!=null)breadcrumb.Text=$"第 {sourcePage+1} 段   /   "+Path.GetFileName(key);
        backSlice.Visible=sourcePage>0;forwardSlice.Visible=more;
        if(more)content=content[..MaxSlice];
        original.Text=content;TopOf(original);
        bool json=key==""||key?.EndsWith(".json",StringComparison.OrdinalIgnoreCase)==true;
        if(json&&!more&&sourcePage==0){
            try{content=JsonNode.Parse(content)?.ToJsonString(Pretty)??content;}
            catch(JsonException){SetNote("保留文件中的原始 JSON 文本");}
        }
        article.ShowContent(content,json);
        jumpTable.Visible=!originalPanel.Visible&&article.Tables>0;
    }

    /// <summary>Viewport and thin draggable rail shared by the virtual report index and document.</summary>
    private abstract class ScrollCanvas:Control
    {
        protected int offset;
        protected int extent;
        protected int Line=>Math.Max(16,Font.Height);
        protected int Usable=>Math.Max(10,Width-13);
        private readonly StudioMotion ease;
        private const int TravelMs=155;
        private int goal;
        private int grab=-1;
        internal bool Animating=>ease.Running;
        internal int Offset=>offset;
        internal void ToTop()=>ScrollAt(0);
        private int Limit=>Math.Max(0,extent-Height);
        protected ScrollCanvas(){
            DoubleBuffered=ResizeRedraw=true;
            Dock=DockStyle.Fill;ForeColor=Ink;BackColor=Color.FromArgb(16,17,19);
            TabStop=true;
            ease=new(this,value=>{
                int next=Math.Clamp((int)Math.Round(value),0,Limit);
                if(next==offset)return;
                offset=next;Invalidate();
            });
            VisibleChanged+=(_,_)=>{if(!Visible && ease.Running)ScrollAt(goal);};
        }

        protected void ScrollAt(int position){
            ease.Cancel();
            offset=Math.Clamp(position,0,Limit);
            Invalidate();
        }

        protected void Travel(int position)
        {
            goal=Math.Clamp(position,0,Limit);
            if(!Visible||!SystemInformation.IsMenuAnimationEnabled||goal==offset){ScrollAt(goal);return;}
            if(!ease.Running)ease.Set(offset);
            ease.Go(goal,TravelMs);
        }

        protected override void OnMouseWheel(MouseEventArgs e)=>Travel((ease.Running?goal:offset)-e.Delta*Line/40);
        protected override bool IsInputKey(Keys key)=>key is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown||base.IsInputKey(key);
        protected override void OnKeyDown(KeyEventArgs e)
        {
            ScrollAt(e.KeyCode switch{Keys.Home=>0,Keys.End=>Limit,Keys.PageUp=>offset-Height+Line,
                Keys.PageDown=>offset+Height-Line,Keys.Up=>offset-Line,Keys.Down=>offset+Line,_=>offset});
            base.OnKeyDown(e);
        }

        private Rectangle Thumb()
        {
            int size=Math.Min(Height,Math.Max(26,(int)((long)Height*Height/Math.Max(1,extent))));
            return new Rectangle(Width-6,(int)((long)offset*(Height-size)/Math.Max(1,Limit)),4,size);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            ease.Cancel();
            if(e.Button!=MouseButtons.Left)return;
            if(e.X<Usable){Pick(e.Y+offset);return;}
            var thumb=Thumb();
            grab=e.Y>=thumb.Top&&e.Y<thumb.Bottom?e.Y-thumb.Top:thumb.Height/2;
            Drag(e.Y);
        }

        protected override void OnMouseMove(MouseEventArgs e){if(grab>=0)Drag(e.Y);else Hover(e.Y+offset);}
        protected override void OnMouseCaptureChanged(EventArgs e){grab=-1;base.OnMouseCaptureChanged(e);}
        protected override void OnMouseUp(MouseEventArgs e){grab=-1;Invalidate();}
        private void Drag(int y)=>ScrollAt((int)((long)(y-grab)*Limit/Math.Max(1,Height-Thumb().Height)));
        protected virtual void Pick(int position){}
        protected virtual void Hover(int position){}
        protected abstract void Render(Graphics canvas);
        protected override void OnPaint(PaintEventArgs e)
        {
            if(Height<=0||Width<20)return;
            offset=Math.Clamp(offset,0,Limit);
            Render(e.Graphics);
            if(Limit>0){
                using var tint=new SolidBrush(grab>=0?Accent:Color.FromArgb(86,87,94));
                e.Graphics.FillRectangle(tint,Thumb());
            }
        }
    }

    /// <summary>Only visible rows are painted. Full path is available on hover or on opening.</summary>
    private sealed class ReportIndex:ScrollCanvas
    {
        private readonly ToolTip tip=new();
        private readonly Font detail=new("Microsoft YaHei UI",8.4f);
        private List<string> entries=[];
        private int hovered=-1,selected=-1,leaving=-1;
        private readonly StudioMotion spotlight;
        internal ReportIndex()=>spotlight=new(this,_=>Invalidate());

        private int Pitch=>Line*3+16;
        protected override void OnFontChanged(EventArgs e){base.OnFontChanged(e);extent=Pitch*(entries?.Count??0);}
        internal string? Current=>selected<0?null:entries[selected];
        internal event Action<string>? Opened;
        internal void Fill(List<string> filtered,string? target)
        {
            entries=filtered;
            selected=target==null?-1:entries.IndexOf(target);
            hovered=-1;tip.SetToolTip(this,null);
            extent=Pitch*entries.Count;ScrollAt(0);
        }

        protected override void Dispose(bool disposing){if(disposing){detail.Dispose();tip.Dispose();}base.Dispose(disposing);}
        protected override void OnMouseLeave(EventArgs e){Hover(-1);base.OnMouseLeave(e);}
        protected override void Hover(int position)
        {
            int index=position<0?entries.Count:position/Pitch;
            if(index==hovered)return;
            leaving=hovered;hovered=index;
            spotlight.Set(0);spotlight.Go(1,135);
            Cursor=index<entries.Count?Cursors.Hand:Cursors.Default;
            tip.SetToolTip(this,index<entries.Count?entries[index]:null);
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode is not (Keys.Up or Keys.Down)||entries.Count==0){base.OnKeyDown(e);return;}
            int next=Math.Clamp(selected+(e.KeyCode==Keys.Down?1:-1),0,entries.Count-1);
            Pick(next*Pitch);
            if(next*Pitch<offset)ScrollAt(next*Pitch);
            if((next+1)*Pitch>offset+Height)ScrollAt((next+1)*Pitch-Height);
        }

        protected override void Pick(int position)
        {
            int index=position/Pitch;
            if(index>=entries.Count)return;
            selected=index;Invalidate();Opened?.Invoke(entries[index]);
        }

        protected override void Render(Graphics canvas)
        {
            int first=offset/Pitch;
            for(int i=first;i<entries.Count&&i*Pitch<offset+Height;i++)
                PaintRow(canvas,i,i*Pitch-offset);
        }

        private void PaintRow(Graphics canvas,int index,int top)
        {
            bool active=index==selected;
            float amount=index==hovered?spotlight.Value:index==leaving?1-spotlight.Value:0;
            Color rest=active?Color.FromArgb(55,34,30):BackColor;
            using var fill=new SolidBrush(StudioMotion.Mix(rest,active?Color.FromArgb(71,40,31):Color.FromArgb(36,37,42),amount));
            canvas.SmoothingMode=SmoothingMode.AntiAlias;
            using var shape=new GraphicsPath();
            shape.AddRoundedRectangle(new RectangleF(0,top,Usable,Pitch-3),new SizeF(9,9));
            canvas.FillPath(fill,shape);
            string path=entries[index];
            string type=path==""?"历史":Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            string category=Path.GetDirectoryName(path)??"";
            string meta=type+"    /    "+(category==""?"本地报告":category);
            int inset=(int)Math.Round(4*amount);
            var box=new Rectangle(12+inset,top+5,Math.Max(1,Usable-27),Line);
            const TextFormatFlags flags=TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
            TextRenderer.DrawText(canvas,meta,detail,box,active?Accent:Gray,flags|TextFormatFlags.SingleLine|TextFormatFlags.PathEllipsis);
            box.Y+=Line+1;box.Height=2*Line;
            string filename=path==""?"旧版快照    v02 · v03":Path.GetFileName(path);
            if(filename.Length>1&&TextRenderer.MeasureText(canvas,filename,Font,Size.Empty,flags).Width>box.Width){
                int split=filename.Length/2;
                while(split>1&&TextRenderer.MeasureText(canvas,filename[..split],Font,Size.Empty,flags).Width>box.Width)split--;
                if(char.IsLowSurrogate(filename[split]))split--;
                if(split>0)filename=filename.Insert(split,"\n");
            }
            TextRenderer.DrawText(canvas,filename,Font,box,Ink,flags|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis);
        }
    }
}
