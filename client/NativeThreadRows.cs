using System.Text.Json.Nodes;
using System.Drawing.Drawing2D;

internal sealed partial class NativeChat
{
    private sealed partial class ThreadDrawer
    {
        internal async Task Search(bool reset)
        {
            int ticket=++generation;
            waiting=true;errorText="";Invalidate();
            try{
                string term=search.Text.Trim();
                var result=await Request("threads?q="+Uri.EscapeDataString(term));
                if(IsDisposed||ticket!=generation)return;
                BuildRows(result["threads"]!.AsArray(),term);
                if(reset)offset=0;
                chosen=-1;ResetViewport();
            }
            catch(Exception issue){
                if(ticket==generation&&!IsDisposed){rows.Clear();extent=0;errorText=issue.Message;ResetViewport();}
            }
            finally{if(ticket==generation&&!IsDisposed){waiting=false;Invalidate();}}
        }

        private void BuildRows(JsonArray records,string term)
        {
            rows.Clear();extent=0;
            bool currentDraft=host.turns.Count==0&&(host.draft.TextLength>0||host.images.Count>0);
            var current=records.OfType<JsonObject>().FirstOrDefault(entry=>entry["id"]!.ToString()==host.threadId);
            if(currentDraft&&(current!=null||term==""||host.draft.Text.Contains(term,StringComparison.OrdinalIgnoreCase))){
                var record=current??new JsonObject{["id"]=host.threadId};
                var description=host.draft.Text.Trim().Split('\n')[0];
                AddRow(record,"当前草稿",description==""?"图片草稿":description,"继续编辑");
            }
            foreach(var record in records.OfType<JsonObject>()){
                if(currentDraft&&record==current)continue;
                DateTimeOffset.TryParse(record["updated"]?.ToString(),out var stamp);
                var date=stamp.LocalDateTime;
                var group=record["pinned"]?.GetValue<bool>()==true?"已置顶":DateGroup(date);
                var count=record["count"]?.GetValue<int>()??0;
                string title=record["title"]!.ToString();
                if(count==0&&title=="新对话")title="未命名草稿";
                AddRow(record,group,title,(count==0?"草稿":$"{count} 条消息")+"    ·    "+date.ToString("MM.dd   HH:mm"));
            }
        }

        private static string DateGroup(DateTime stamp)=>(DateTime.Today-stamp.Date).Days switch{
            <=0=>"今天",1=>"昨天",<7=>"最近七天",_=>stamp.ToString("yyyy 年 M 月")
        };

        private void AddRow(JsonObject record,string group,string title,string detail)
        {
            string label=group==lastGroup&&rows.Count!=0?"":group;
            lastGroup=group;
            if(label!="")extent+=ScaleAt(34);
            rows.Add(new(record,extent,label,title,detail));
            extent+=ScaleAt(64);
        }
        private string lastGroup="";

        // Ordered, uneven rows include optional day headings. O(log n) hit tests.
        private int FirstRow(int local)
        {
            int low=0,high=rows.Count,rowHeight=ScaleAt(64);
            while(low<high){
                int mid=low+(high-low)/2;
                if(rows[mid].Top+rowHeight<=local)low=mid+1;else high=mid;
            }
            return low;
        }

        private int Hit(int y)
        {
            if(y<StartY||y>=EndY||waiting||debounce.Enabled)return -1;
            int local=y-StartY+offset;
            int index=FirstRow(local);
            return index<rows.Count&&rows[index].Top<=local&&local<rows[index].Top+ScaleAt(61)?index:-1;
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            int index=Hit(args.Y);
            Cursor=index>=0||(mode=="menu"&&args.Y>=EndY)?Cursors.Hand:Cursors.Default;
            if(!scrollMotion.Running)Highlight(index);
            base.OnMouseMove(args);
        }

        protected override void OnMouseLeave(EventArgs args)
        {
            Highlight(-1);base.OnMouseLeave(args);
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            base.OnMouseDown(args);
            if(submitting)return;
            if(mode=="menu"&&args.Y>=EndY+ScaleAt(10)&&args.Y<=EndY+ScaleAt(50)){
                int position=(args.X-ScaleAt(12))/Math.Max(1,(Width-ScaleAt(24))/3);
                if(position==0)_=Act("pin");
                else SetMode(position==1?"rename":"delete");
                return;
            }
            int index=Hit(args.Y);
            if(index<0){SetMode("");return;}
            chosen=index;
            if((args.Button==MouseButtons.Right||args.X>=Width-ScaleAt(60))&&rows[index].Record["revision"]!=null){
                selected=rows[index].Record;SetMode("menu");
            }
            else _=Open(index);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            if(Width<100||Height<160)return;
            var canvas=args.Graphics;
            canvas.Clear(paper);
            canvas.SmoothingMode=SmoothingMode.AntiAlias;
            using var border=new Pen(line);
            canvas.DrawLine(border,Width-1,0,Width-1,Height);
            canvas.DrawLine(border,0,Height-1,Width,Height-1);
            DrawTextLine(canvas,"历史会话",heading,new(ScaleAt(20),ScaleAt(10),Width-ScaleAt(90),ScaleAt(42)),ivory);
            DrawCard(canvas,new(ScaleAt(16),ScaleAt(60),Width-ScaleAt(32),ScaleAt(40)),surface);
            using var icon=new Pen(quiet,1.6f);
            canvas.DrawEllipse(icon,ScaleAt(26),ScaleAt(73),ScaleAt(10),ScaleAt(10));
            canvas.DrawLine(icon,ScaleAt(35),ScaleAt(82),ScaleAt(39),ScaleAt(86));
            DrawRows(canvas);
            DrawFooter(canvas);
        }

        private void DrawRows(Graphics canvas)
        {
            var saved=canvas.Save();
            canvas.SetClip(new Rectangle(0,StartY,Width,Math.Max(0,EndY-StartY)));
            if(rows.Count==0){
                string message=waiting?"正在读取本机会话…":search.TextLength==0?"暂无会话，开始聊天后会自动保存":"没有匹配的会话，试试其他关键词";
                DrawTextLine(canvas,message,nameFont,new(ScaleAt(20),StartY,Width-ScaleAt(40),ScaleAt(55)),quiet);
            }
            for(int i=FirstRow(offset);i<rows.Count;i++){
                int top=StartY+rows[i].Top-offset;
                if(top>EndY+ScaleAt(34))break;
                if(top+ScaleAt(64)>StartY)DrawEntry(canvas,i,top);
            }
            if(Maximum>0&&EndY>StartY){
                int length=EndY-StartY,thumb=Math.Max(18,(int)(length*(double)length/extent));
                using var brush=new SolidBrush(line);
                canvas.FillRectangle(brush,Width-ScaleAt(6),StartY+(int)((length-thumb)*(double)offset/Maximum),ScaleAt(3),thumb);
            }
            canvas.Restore(saved);
        }

        private void DrawEntry(Graphics canvas,int index,int top)
        {
            var row=rows[index];
            bool active=host.threadId==row.Record["id"]!.ToString();
            if(row.Group!="")DrawTextLine(canvas,row.Group,caption,
                new(ScaleAt(22),top-ScaleAt(34),Width-ScaleAt(45),ScaleAt(32)),quiet);
            float tint=index==hover?highlight.Value:index==previousHover?previousTint*(1-highlight.Value):0;
            Color rest=active?Color.FromArgb(50,34,31):index==chosen?surface:paper;
            if(active||index==chosen||tint>0)
                DrawCard(canvas,new(ScaleAt(12),top,Width-ScaleAt(24),ScaleAt(61)),
                    StudioMotion.Mix(rest,active?Color.FromArgb(67,40,34):Color.FromArgb(37,38,43),tint));
            if(index==chosen){
                using var mark=new SolidBrush(Accent);
                canvas.FillRectangle(mark,ScaleAt(14),top+ScaleAt(18),ScaleAt(2),ScaleAt(25));
            }
            int left=ScaleAt(24)+(int)Math.Round(tint*ScaleAt(3)),width=Width-left-ScaleAt(61);
            DrawTextLine(canvas,row.Title,nameFont,new(left,top+ScaleAt(4),width,ScaleAt(28)),active?Accent:ivory);
            DrawTextLine(canvas,row.Detail,caption,new(left,top+ScaleAt(31),width,ScaleAt(24)),quiet);
            if(row.Record["revision"]!=null)DrawTextLine(canvas,"•••",caption,new(Width-ScaleAt(49),top,ScaleAt(37),ScaleAt(60)),StudioMotion.Mix(quiet,Accent,tint));
        }

        private void DrawFooter(Graphics canvas)
        {
            using var pen=new Pen(line);canvas.DrawLine(pen,0,EndY,Width,EndY);
            int gap=ScaleAt(16);
            var footer=new Rectangle(gap,Height-ScaleAt(37),Width-2*gap,ScaleAt(32));
            if(mode is "rename" or "delete"){
                string text=mode=="rename"?"更改会话标题":"永久删除这条会话？无法恢复";
                DrawTextLine(canvas,errorText!=""?errorText:text,caption,new(gap,EndY,footer.Width,ScaleAt(33)),errorText==""?quiet:Accent);
                DrawCard(canvas,new(gap,Height-ScaleAt(103),footer.Width,ScaleAt(38)),surface);
                if(mode=="delete")DrawTextLine(canvas,selected!["title"]!.ToString(),nameFont,new(gap+9,Height-ScaleAt(103),footer.Width-20,ScaleAt(38)),ivory);
                return;
            }
            if(mode=="menu")DrawActions(canvas);
            string summary=waiting?"检索中…":$"{Count} 条会话     ·     Esc 收起";
            DrawTextLine(canvas,errorText!=""?errorText:summary,caption,footer,errorText==""?quiet:Accent);
        }

        private void DrawActions(Graphics canvas)
        {
            string[] labels=[selected!["pinned"]!.GetValue<bool>()?"取消置顶":"置顶","重命名","删除"];
            int width=(Width-ScaleAt(24))/3;
            for(int i=0;i<labels.Length;i++){
                var rect=new Rectangle(ScaleAt(12)+width*i,EndY+ScaleAt(10),width-ScaleAt(4),ScaleAt(38));
                DrawCard(canvas,rect,surface);
                TextRenderer.DrawText(canvas,labels[i],nameFont,rect,i==2?Accent:ivory,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
            }
        }

        private static void DrawTextLine(Graphics canvas,string value,Font font,Rectangle rect,Color ink)=>
            TextRenderer.DrawText(canvas,value,font,rect,ink,TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|
                TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);

        private void DrawCard(Graphics canvas,Rectangle rect,Color color)
        {
            using var corner=new GraphicsPath();
            corner.AddRoundedRectangle(rect,new Size(ScaleAt(10),ScaleAt(10)));
            using var brush=new SolidBrush(color);canvas.FillPath(brush,corner);
        }
    }
}
