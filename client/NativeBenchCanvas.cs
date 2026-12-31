using System.Drawing.Drawing2D;
using System.Text.Json.Nodes;

internal sealed partial class NativeBench
{
    private sealed class DraftSurface : Panel
    {
        internal event MouseEventHandler? ZoomRequested;
        internal DraftSurface(){
            Dock=DockStyle.Fill;DoubleBuffered=true;ResizeRedraw=true;BackColor=Mist;AutoScroll=true;
            SetStyle(ControlStyles.Selectable,true);TabStop=true;
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if((ModifierKeys&Keys.Control)!=0)ZoomRequested?.Invoke(this,e);
            else base.OnMouseWheel(e);
        }
    }

    private readonly DraftSurface board=new();
    private readonly Stack<JsonNode> snapshots=new();
    private readonly Label nodeReadout=Caption("选择一个模块查看说明",9.5f,Gray);
    private readonly Label zoomLabel=Caption("100%",9,Ink);
    private bool pan;
    private Point panStart,panScroll;
    private JsonNode? drawing,selected,connectFrom;
    private string? revision;
    private bool dirty,dragging;
    private PointF origin;
    private float zoom=0.5f;
    private JsonObject[] Nodes=>drawing?["nodes"]?.AsArray().OfType<JsonObject>().ToArray()??[];
    private JsonObject[] Edges=>drawing?["edges"]?.AsArray().OfType<JsonObject>().ToArray()??[];
    private const string DefaultSketch="""{"version": 1, "title": "F/C、时间 T 与跨层 J · 设计草稿", "nodes": [{"id": "group-overall", "title": "红色 1 · 总体记忆模块", "description": "整体边界与内部结构由你调整。", "kind": "group", "color": "red", "x": 370, "y": 100, "width": 1700, "height": 1030, "parent": null}, {"id": "group-fast", "title": "蓝色 2 · 快结构子单元", "description": "接收与处理新经历。", "kind": "group", "color": "blue", "x": 425, "y": 210, "width": 610, "height": 485, "parent": "group-overall"}, {"id": "group-slow", "title": "黑色 3 · 慢结构子单元", "description": "保存经过选择与沉淀的内容。", "kind": "group", "color": "black", "x": 1350, "y": 210, "width": 610, "height": 485, "parent": "group-overall"}, {"id": "ffn", "title": "原有 FFN ＋读取投影", "description": "图中摆放为设计设想，不代表当前代码。", "kind": "base", "color": "white", "x": 90, "y": 385, "width": 220, "height": 100, "parent": null}, {"id": "fast", "title": "快结构 F", "description": "先接收和处理经历。", "kind": "memory", "color": "blue", "x": 485, "y": 310, "width": 190, "height": 90, "parent": "group-fast"}, {"id": "fast-read", "title": "快记忆读取", "description": "从 F 提取与当前情况有关的信息。", "kind": "memory", "color": "blue", "x": 735, "y": 430, "width": 190, "height": 90, "parent": "group-fast"}, {"id": "review", "title": "巩固判断 · 待设计", "description": "不是每次都写 C；判断依据和训练方式待共同确定。", "kind": "control", "color": "yellow", "x": 1060, "y": 355, "width": 220, "height": 110, "parent": "group-overall"}, {"id": "slow", "title": "慢结构 C", "description": "承载经过选择和沉淀的记忆。", "kind": "memory", "color": "black", "x": 1410, "y": 310, "width": 190, "height": 90, "parent": "group-slow"}, {"id": "slow-read", "title": "慢记忆读取", "description": "读取 C 不等于写入 C。", "kind": "memory", "color": "black", "x": 1660, "y": 430, "width": 190, "height": 90, "parent": "group-slow"}, {"id": "time", "title": "时间 T", "description": "时间间隔、事件时间与接收时间。", "kind": "time", "color": "teal", "x": 500, "y": 815, "width": 190, "height": 90, "parent": "group-overall"}, {"id": "write", "title": "写入与槽位分配", "description": "需进一步确定与 F、C 之间的关系。", "kind": "control", "color": "yellow", "x": 765, "y": 815, "width": 210, "height": 90, "parent": "group-overall"}, {"id": "previous-j", "title": "上一层的 J", "description": "跨层连接的角色待进一步确定。", "kind": "memory", "color": "yellow", "x": 1040, "y": 815, "width": 190, "height": 90, "parent": "group-overall"}, {"id": "combine", "title": "读取寻址与组合", "description": "如何组合 F、C 与 J，由你通过连线确定。", "kind": "control", "color": "yellow", "x": 1330, "y": 815, "width": 210, "height": 90, "parent": "group-overall"}, {"id": "next-j", "title": "生成传往下一层的 J", "description": "连接下一层。", "kind": "output", "color": "white", "x": 2160, "y": 385, "width": 210, "height": 100, "parent": null}], "edges": [{"id": "e1", "source": "ffn", "target": "fast", "label": "待确认", "style": "dashed"}, {"id": "e2", "source": "fast", "target": "fast-read", "label": "读取", "style": "solid"}, {"id": "e3", "source": "fast", "target": "review", "label": "候选", "style": "dashed"}, {"id": "e4", "source": "review", "target": "slow", "label": "选择性沉淀 · 待设计", "style": "dashed"}, {"id": "e5", "source": "slow", "target": "slow-read", "label": "读取", "style": "solid"}, {"id": "e6", "source": "time", "target": "review", "label": "", "style": "dashed"}, {"id": "e7", "source": "fast-read", "target": "combine", "label": "", "style": "dashed"}, {"id": "e8", "source": "slow-read", "target": "combine", "label": "", "style": "dashed"}, {"id": "e9", "source": "previous-j", "target": "combine", "label": "", "style": "dashed"}, {"id": "e10", "source": "combine", "target": "next-j", "label": "待确认", "style": "dashed"}]}""";
    private const string Palette="""[["分组", [["总体记忆模块", "group", "red"], ["快结构单元", "group", "blue"], ["慢结构单元", "group", "black"]]], ["原有模型", [["输入经历", "base", "white"], ["Qwen 4B", "base", "white"], ["词嵌入", "base", "white"], ["注意力 / DeltaNet", "base", "white"], ["层归一化", "base", "white"], ["原有 FFN", "base", "white"], ["门控投影", "base", "white"], ["展开投影", "base", "white"], ["SiLU 与逐元素乘", "base", "white"], ["输出投影", "base", "white"], ["读取投影", "base", "white"], ["残差连接", "base", "white"], ["模型输出", "output", "white"]]], ["记忆模块", [["快结构 F", "memory", "blue"], ["慢结构 C", "memory", "black"], ["快记忆读取", "memory", "blue"], ["慢记忆读取", "memory", "black"], ["记忆槽位", "memory", "yellow"], ["写入提案 W", "memory", "yellow"], ["写入与槽位分配", "memory", "yellow"], ["读取寻址", "memory", "yellow"], ["有效连接 M", "memory", "yellow"], ["上一层 J", "memory", "yellow"], ["传往下一层 J", "memory", "yellow"], ["时间 T", "time", "teal"], ["事件 / 接收时间", "time", "teal"]]], ["控制与学习", [["积累与证据", "control", "teal"], ["巩固判断", "control", "yellow"], ["选择性写入 C", "control", "yellow"], ["暂不写入", "control", "yellow"], ["遗忘 / 纠正", "control", "yellow"], ["上下文压缩", "control", "teal"], ["损失函数", "control", "yellow"], ["优化器 / 学习率", "control", "yellow"], ["记忆交换对照", "control", "yellow"], ["重启后验证", "control", "yellow"], ["训练与验证", "control", "yellow"], ["自定义模块", "control", "white"]]]]""";

    private JsonNode? hovered;
    private PointF pointer;
    private readonly System.Windows.Forms.Timer emphasis=new(){Interval=32};
    private long selectedAt;

    private Panel Architecture()
    {
        var tools=Strip();
        tools.Controls.Add(ActionButton("添加模块",ShowPalette,true));
        tools.Controls.Add(ActionButton("连线",StartLink));
        tools.Controls.Add(ActionButton("编辑",EditNode));
        tools.Controls.Add(ActionButton("撤销",Undo));
        tools.Controls.Add(ActionButton("删除",Erase));
        tools.Controls.Add(ActionButton("－",()=>ScaleBoard(zoom/1.25f)));
        zoomLabel.Size=new Size(54,32);
        zoomLabel.TextAlign=ContentAlignment.MiddleCenter;
        tools.Controls.Add(zoomLabel);
        tools.Controls.Add(ActionButton("＋",()=>ScaleBoard(zoom*1.25f)));
        tools.Controls.Add(ActionButton("适配",Fit));
        tools.Controls.Add(ActionButton("文件",FileMenu));
        tools.Controls.Add(ActionButton("保存",SaveDrawing,true));
        board.Paint+=(_,paint)=>DrawBoard(paint.Graphics);
        board.MouseDown+=(_,mouse)=>BeginInteraction(mouse);
        board.MouseMove+=(_,mouse)=>DragInteraction(mouse);
        board.MouseLeave+=(_,_)=>{hovered=null;board.Invalidate();};
        board.VisibleChanged+=(_,_)=>{if(!board.Visible){emphasis.Stop();hovered=null;connectFrom=null;}};
        board.Disposed+=(_,_)=>emphasis.Dispose();
        emphasis.Tick+=(_,_)=>{
            if(!board.Visible||selected==null||Environment.TickCount64-selectedAt>=420)emphasis.Stop();
            board.Invalidate();
        };
        board.MouseUp+=(_,_)=>EndInteraction();
        board.ZoomRequested+=(_,mouse)=>ZoomAt(mouse);
        board.DoubleClick+=(_,_)=>EditNode();
        board.KeyDown+=(_,key)=>HandleShortcut(key);
        nodeReadout.Dock=DockStyle.Bottom;
        nodeReadout.Height=39;
        var stage=new Panel{Dock=DockStyle.Fill};
        stage.Controls.AddRange([board,nodeReadout]);
        return Section(stage,"架构设计草稿",tools);
    }

    private void StartLink()
    {
        connectFrom=selected;
        if(connectFrom!=null){
            pointer=Center(Box(connectFrom));
            board.Cursor=Cursors.Cross;
            board.Focus();
        }
        SetNote(selected==null?"先选中起始模块":"点选目标模块完成连线，Esc 取消");
        board.Invalidate();
    }

    internal void CheckCanvasControls()
    {
        if(drawing==null||dirty)throw new IOException("需要在干净画布上验证");
        var before=drawing.ToJsonString();
        var node=Nodes.FirstOrDefault(n=>TextOf(n,"kind")!="group")??throw new IOException("无可选择模块");
        Fit();
        float initial=zoom;
        ScaleBoard(initial>=2?initial/2:initial*1.25f);
        if(zoom==initial)throw new IOException("缩放失效");
        HandleShortcut(new KeyEventArgs(Keys.Control|Keys.D0));
        if(Math.Abs(initial-zoom)>.02f)throw new IOException("缩放复位异常");
        var point=Center(Box(node));
        Pick(Point.Round(new PointF(point.X*zoom,point.Y*zoom)));
        EndInteraction();
        if(selected==null)throw new IOException("未选中模块");
        StartLink();
        if(connectFrom==null)throw new IOException("连线未开始");
        HandleShortcut(new KeyEventArgs(Keys.Escape));
        if(selected!=null||connectFrom!=null||dirty||before!=drawing.ToJsonString())
            throw new IOException("结束连线后的画布状态异常");
    }

    private void HandleShortcut(KeyEventArgs key)
    {
        switch(key.KeyData){
            case Keys.Escape:connectFrom=selected=hovered=null;EndInteraction();SetNote("已退出选择");break;
            case Keys.Control|Keys.Z:Undo();break;
            case Keys.Control|Keys.S:SaveDrawing();break;
            case Keys.Control|Keys.D0:Fit();break;
            case Keys.Enter:EditNode();break;
            default:return;
        }
        key.Handled=key.SuppressKeyPress=true;
    }

    private void BeginInteraction(MouseEventArgs mouse)
    {
        if(mouse.Button is not (MouseButtons.Left or MouseButtons.Middle))return;
        board.Focus();
        if(mouse.Button==MouseButtons.Left)Pick(mouse.Location);
        pan=mouse.Button==MouseButtons.Middle||selected==null;
        panStart=mouse.Location;panScroll=board.AutoScrollPosition;
        board.Cursor=pan?Cursors.Hand:Cursors.SizeAll;
        RefreshNode();
    }

    private void DragInteraction(MouseEventArgs mouse)
    {
        if(!pan&&!dragging){
            pointer=MapPoint(mouse.Location);
            var nearest=Hit(pointer);
            if(nearest!=hovered||connectFrom!=null){
                hovered=nearest;
                board.Cursor=connectFrom!=null?Cursors.Cross:hovered!=null?Cursors.Hand:Cursors.Default;
                board.Invalidate();
            }
            return;
        }
        if(mouse.Button==MouseButtons.None){EndInteraction();return;}
        if(!pan){MoveNode(mouse.Location);return;}
        board.AutoScrollPosition=new Point(panStart.X-mouse.X-panScroll.X,panStart.Y-mouse.Y-panScroll.Y);
    }

    private void EndInteraction()
    {
        pan=dragging=moving=false;
        board.Cursor=Cursors.Default;
        ScaleBoard(zoom);
    }

    private void ZoomAt(MouseEventArgs mouse)
    {
        if((ModifierKeys & Keys.Control)==0)return;
        if(mouse is HandledMouseEventArgs handled)handled.Handled=true;
        var anchor=MapPoint(mouse.Location);
        ScaleBoard(mouse.Delta>0?zoom*1.15f:zoom/1.15f);
        board.AutoScrollPosition=new Point((int)(anchor.X*zoom)-mouse.X,(int)(anchor.Y*zoom)-mouse.Y);
    }

    private void RefreshNode()
    {
        zoomLabel.Text=zoom.ToString("P0");
        nodeReadout.Text=selected==null?$"{Nodes.Length} 个模块    ·    {Edges.Length} 条连接    ·    Ctrl + 滚轮缩放，拖动空白区域平移":
            $"{TextOf(selected,"title")}    /    {selected["description"]?.ToString()??"双击编辑模块说明"}";
    }

    private static ContextMenuStrip CanvasMenu()
    {
        var menu=new ContextMenuStrip{BackColor=Mist,ForeColor=Ink,ShowImageMargin=false};
        menu.Renderer=new ToolStripProfessionalRenderer(new CanvasColors()){RoundedEdges=false};
        menu.Opening+=(_,_)=>{
            foreach(var option in menu.Items.OfType<ToolStripMenuItem>()){
                option.ForeColor=Ink;
                if(!option.HasDropDownItems)continue;
                option.DropDown.BackColor=Mist;
                option.DropDown.ForeColor=Ink;
                option.DropDown.Renderer=menu.Renderer;
            }
        };
        return menu;
    }

    private sealed class CanvasColors:ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground=>Mist;
        public override Color MenuBorder=>Color.FromArgb(51,51,55);
        public override Color MenuItemBorder=>Accent;
        public override Color MenuItemSelected=>Color.FromArgb(69,45,41);
        public override Color ImageMarginGradientBegin=>Mist;
        public override Color ImageMarginGradientMiddle=>Mist;
        public override Color ImageMarginGradientEnd=>Mist;
    }

    private void ShowPalette()
    {
        if(drawing==null)return;
        var menu=CanvasMenu();
        foreach(var group in JsonNode.Parse(Palette)!.AsArray().OfType<JsonArray>())
        {
            var category=new ToolStripMenuItem(group[0]!.ToString());
            foreach(var entry in group[1]!.AsArray().OfType<JsonArray>())
                category.DropDownItems.Add(entry[0]!.ToString(),null,(_,_)=>AddNode(entry));
            menu.Items.Add(category);
        }
        menu.Closed+=(_,_)=>menu.Dispose();
        menu.Show(board,Point.Empty);
    }

    private void FileMenu()
    {
        if(drawing==null)return;
        var menu=CanvasMenu();
        menu.Items.Add("导出 JSON",null,(_,_)=>ExchangeDrawing(false));
        menu.Items.Add("导入 JSON",null,(_,_)=>ExchangeDrawing(true));
        menu.Items.Add("查看数据流",null,(_,_)=>Details("数据流",drawing["edges"]));
        menu.Closed+=(_,_)=>menu.Dispose();
        menu.Show(board,new Point(board.Width/2,0));
    }

    private void ExchangeDrawing(bool importing)
    {
        using FileDialog dialog=importing?new OpenFileDialog():new SaveFileDialog{FileName="architecture-design.json"};
        dialog.Filter="JSON|*.json";
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try
        {
            if(!importing){File.WriteAllText(dialog.FileName,ShowValue(drawing));return;}
            if(new FileInfo(dialog.FileName).Length>1000000)throw new InvalidDataException("画布不能超过 1 MB");
            var candidate=JsonNode.Parse(File.ReadAllText(dialog.FileName));
            if(candidate?["version"]?.ToString()!="1" || candidate["nodes"] is not JsonArray nodes || nodes.Count>200 ||
                candidate["edges"] is not JsonArray edges || edges.Count>400)throw new InvalidDataException("架构格式不匹配");
            foreach(var entry in nodes.Concat(edges))
                if(entry is not JsonObject)throw new InvalidDataException("无法识别的节点或连线");
            foreach(var node in nodes.OfType<JsonObject>())_ = Box(node);
            Remember();
            drawing=candidate;
            selected=connectFrom=null;
            Fit();
        }
        catch(Exception error){SetNote("操作失败 · "+error.Message,true);}
    }

    private bool DiscardChanges()=>!dirty || MessageBox.Show(this,"放弃画布未保存的修改？","刷新",MessageBoxButtons.YesNo)==DialogResult.Yes;
    private void LoadDrawing(JsonNode packet)
    {
        drawing=packet["design"]?.DeepClone()??JsonNode.Parse(DefaultSketch);
        revision=packet["revision"]?.ToString();
        selected=connectFrom=null;
        snapshots.Clear();
        dirty=false;
        Fit();
    }

    private async void SaveDrawing()
    {
        if(sending || drawing==null)return;
        sending=true;
        board.Enabled=false;
        try
        {
            var target=drawing.DeepClone();
            var packet=await Post("architecture-canvas",new{design=target,expected_revision=revision});
            if(IsDisposed)return;
            revision=packet["revision"]?.ToString();
            dirty=!JsonNode.DeepEquals(target,drawing);
            SetNote(dirty?"已保存快照，后续修改待保存":"画布已保存到本地项目");
        }
        catch(Exception error){SetNote("未保存 · "+error.Message,true);}
        finally{sending=false;if(!IsDisposed)board.Enabled=true;}
    }

    private void Remember()
    {
        if(drawing==null)return;
        if(snapshots.Count>=50)snapshots.Clear();
        snapshots.Push(drawing.DeepClone());
        dirty=true;
        SetNote("草稿有未保存的修改");
    }

    private void Undo()
    {
        if(!snapshots.TryPop(out var previous))return;
        drawing=previous;
        selected=connectFrom=null;
        dirty=true;
        RefreshNode();board.Invalidate();
    }

    private void AddNode(JsonArray entry)
    {
        Remember();
        var center=MapPoint(new Point(board.Width/2,board.Height/2));
        bool group=entry[1]?.ToString()=="group";
        selected=new JsonObject{["id"]=Guid.NewGuid().ToString("N"),["title"]=entry[0]?.ToString(),
            ["kind"]=entry[1]?.ToString(),["color"]=entry[2]?.ToString(),["width"]=group?600:210,["height"]=group?320:100,
            ["x"]=Math.Clamp(center.X-100,0,20000),["y"]=Math.Clamp(center.Y-50,0,20000)};
        drawing!["nodes"]!.AsArray().Add(selected);
        RefreshNode();board.Invalidate();
    }

    private void Erase()
    {
        if(selected==null)return;
        Remember();
        string id=TextOf(selected,"id");
        foreach(var edge in Edges.Where(edge=>TextOf(edge,"source")==id||TextOf(edge,"target")==id))
            drawing!["edges"]!.AsArray().Remove(edge);
        foreach(var node in Nodes.Where(node=>TextOf(node,"parent")==id))node["parent"]=null;
        drawing!["nodes"]!.AsArray().Remove(selected);
        selected=connectFrom=null;
        RefreshNode();board.Invalidate();
    }

    private void EditNode()
    {
        if(selected==null)return;
        using var edit=new Form{Size=new Size(428,298),StartPosition=FormStartPosition.CenterParent,
            Padding=new Padding(15),Text="模块属性",Font=Font,BackColor=Color.FromArgb(16,17,19)};
        var name=new TextBox{ForeColor=Ink,BackColor=Mist,BorderStyle=BorderStyle.FixedSingle,Text=TextOf(selected,"title"),Dock=DockStyle.Top,MaxLength=100};
        var body=new TextBox{ForeColor=Ink,BackColor=Mist,BorderStyle=BorderStyle.FixedSingle,Text=selected["description"]?.ToString(),Dock=DockStyle.Fill,Multiline=true,MaxLength=4000,PlaceholderText="模块说明"};
        var save=ActionButton("应用",()=>edit.DialogResult=DialogResult.OK,true);
        save.Dock=DockStyle.Bottom;
        edit.Controls.AddRange([body,name,save]);
        LibraryMenuRenderer.DarkTitle(edit);
        if(edit.ShowDialog(this)!=DialogResult.OK || string.IsNullOrWhiteSpace(name.Text))return;
        Remember();
        selected["title"]=name.Text.Trim();
        selected["description"]=body.Text;
        RefreshNode();board.Invalidate();
    }

    private static float Number(JsonNode node,string field)=>Math.Clamp(float.Parse(node[field]!.ToString(),System.Globalization.CultureInfo.InvariantCulture),0,30000);
    private static RectangleF Box(JsonNode node)=>new(Number(node,"x"),Number(node,"y"),Number(node,"width"),Number(node,"height"));
    private static PointF Center(RectangleF rect)=>new(rect.Left+rect.Width/2,rect.Top+rect.Height/2);
    private PointF MapPoint(Point point)=>new((point.X-board.AutoScrollPosition.X)/zoom,(point.Y-board.AutoScrollPosition.Y)/zoom);
    private void Fit()
    {
        board.AutoScrollPosition=Point.Empty;
        var bounds=Nodes.Select(Box).Aggregate(new RectangleF(0,0,1,1),RectangleF.Union);
        ScaleBoard(Math.Min(board.Width/(bounds.Right+65),board.Height/(bounds.Bottom+65)));
    }

    private void ScaleBoard(float value)
    {
        zoom=Math.Clamp(value,0.035f,2f);
        var bounds=Nodes.Select(Box).Aggregate(new RectangleF(0,0,1,1),RectangleF.Union);
        board.AutoScrollMinSize=new Size((int)((bounds.Right+40)*zoom),(int)((bounds.Bottom+40)*zoom));
        RefreshNode();board.Invalidate();
    }

    private JsonObject? Hit(PointF point)
    {
        JsonObject? hitGroup=null;
        foreach(var node in Nodes.Reverse()){
            if(!Box(node).Contains(point))continue;
            if(TextOf(node,"kind")!="group")return node;
            hitGroup??=node;
        }
        return hitGroup;
    }

    private void Pick(Point point)
    {
        if(drawing==null)return;
        origin=MapPoint(point);
        selected=Hit(origin);
        selectedAt=Environment.TickCount64;
        if(selected!=null && board.Visible && SystemInformation.IsMenuAnimationEnabled)emphasis.Start();
        if(connectFrom!=null && selected!=null && selected!=connectFrom)
        {
            Remember();
            drawing["edges"]!.AsArray().Add(new JsonObject{["id"]=Guid.NewGuid().ToString("N"),
                ["source"]=TextOf(connectFrom,"id"),["target"]=TextOf(selected,"id"),["style"]="solid",["label"]=""});
        }
        else dragging=selected!=null;
        connectFrom=null;
        RefreshNode();board.Invalidate();
    }

    private void MoveNode(Point point)
    {
        if(!dragging || selected==null)return;
        var next=MapPoint(point);
        if(origin==next)return;
        if(!moving)Remember();
        moving=true;
        var ids=new HashSet<string>{TextOf(selected,"id")};
        int oldCount;
        do{oldCount=ids.Count;foreach(var child in Nodes.Where(node=>ids.Contains(TextOf(node,"parent"))))ids.Add(TextOf(child,"id"));}while(ids.Count>oldCount);
        foreach(var node in Nodes.Where(node=>ids.Contains(TextOf(node,"id"))))
        {
            node["x"]=(double)Math.Clamp(Number(node,"x")+next.X-origin.X,0,20000);
            node["y"]=(double)Math.Clamp(Number(node,"y")+next.Y-origin.Y,0,20000);
        }
        origin=next;
        board.Invalidate();
    }
    private bool moving;
    private void DrawBoard(Graphics canvas)
    {
        using var dot=new SolidBrush(Color.FromArgb(57,57,62));
        int spacing=Math.Max(8,(int)(20*DeviceDpi/96f));
        for(int x=board.AutoScrollPosition.X%spacing;x<board.Width;x+=spacing)
            for(int y=board.AutoScrollPosition.Y%spacing;y<board.Height;y+=spacing)
                canvas.FillRectangle(dot,x,y,1.5f,1.5f);
        canvas.TranslateTransform(board.AutoScrollPosition.X,board.AutoScrollPosition.Y);
        canvas.ScaleTransform(zoom,zoom);
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        using var font=new Font("Microsoft YaHei UI",Math.Clamp(11/zoom,13,28),FontStyle.Bold,GraphicsUnit.Pixel);
        var nodes=Nodes;
        foreach(var group in nodes.Where(node=>TextOf(node,"kind")=="group"))DrawBlock(canvas,group,font,true);
        foreach(var edge in Edges)
        {
            var from=nodes.FirstOrDefault(node=>TextOf(node,"id")==TextOf(edge,"source"));
            var to=nodes.FirstOrDefault(node=>TextOf(node,"id")==TextOf(edge,"target"));
            if(from==null||to==null)continue;
            bool highlight=selected==null || selected==from || selected==to;
            using var pen=new Pen(highlight?Accent:Color.FromArgb(169,181,207),Math.Max(2,1.5f/zoom)){DashStyle=TextOf(edge,"style")=="dashed"?DashStyle.Dash:DashStyle.Solid};
            var start=Center(Box(from));
            var target=Box(to);
            var end=Center(target);
            float offsetX=start.X-end.X,offsetY=start.Y-end.Y;
            var factor=Math.Max(Math.Abs(offsetX)*2/Math.Max(1,target.Width),Math.Abs(offsetY)*2/Math.Max(1,target.Height));
            if(factor<=1)continue;
            using var arrow=new AdjustableArrowCap(4f,5f);
            pen.CustomEndCap=arrow;
            canvas.DrawLine(pen,start,new PointF(end.X+offsetX/factor,end.Y+offsetY/factor));
        }
        if(connectFrom!=null){
            var target=hovered!=null&&hovered!=connectFrom?Center(Box(hovered)):pointer;
            using var ghost=new Pen(Accent,1.6f/zoom){DashStyle=DashStyle.Dash};
            canvas.DrawLine(ghost,Center(Box(connectFrom)),target);
        }
        foreach(var node in nodes.Where(node=>TextOf(node,"kind")!="group"))DrawBlock(canvas,node,font,false);
    }

    private void DrawBlock(Graphics canvas,JsonObject node,Font font,bool group)
    {
        var rect=Box(node);
        var accent=TextOf(node,"color") switch{"red"=>Color.FromArgb(255,151,133),"blue"=>Accent,"yellow"=>Color.FromArgb(240,193,115),
            "black"=>Ink,"teal"=>Color.FromArgb(99,214,203),_=>Gray};
        using var stroke=new Pen(node==selected?Accent:node==hovered?Ink:accent,(node==selected?3:node==hovered?2:1)/zoom);
        using var fill=new SolidBrush(node==selected?Color.FromArgb(70,42,36):group?Color.FromArgb(13,accent):Color.FromArgb(38,39,45));
        using var shape=new GraphicsPath();
        shape.AddRoundedRectangle(rect,new SizeF(16,16));
        if(node==selected&&emphasis.Enabled){
            float t=Math.Clamp((Environment.TickCount64-selectedAt)/420f,0,1);
            using var halo=new Pen(Color.FromArgb((int)(105*(1-t)),Accent),(6+15*t)/zoom);
            canvas.DrawPath(halo,shape);
        }
        canvas.FillPath(fill,shape);
        canvas.DrawPath(stroke,shape);
        using var ink=new SolidBrush(accent);
        using var alignment=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=group?StringAlignment.Near:StringAlignment.Center};
        canvas.DrawString(TextOf(node,"title"),font,ink,RectangleF.Inflate(rect,-5,-6),alignment);
    }
}
