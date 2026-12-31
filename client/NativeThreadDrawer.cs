using System.Text.Json.Nodes;
using System.Drawing.Drawing2D;

internal sealed partial class NativeChat
{
    /// <summary>One retained, in-window conversation picker. Only visible rows are drawn.</summary>
    private sealed partial class ThreadDrawer:Panel,IMessageFilter
    {
        private readonly NativeChat host;
        private readonly Color paper=Color.FromArgb(16,17,19),surface=Color.FromArgb(27,28,32),
            line=Color.FromArgb(51,51,55),quiet=Color.FromArgb(170,169,175),ivory=Color.FromArgb(244,241,235);
        private readonly TextBox search=new(){BorderStyle=BorderStyle.None,MaxLength=400,
            AccessibleName="搜索会话",PlaceholderText="搜索标题或历史问题"};
        private readonly TextBox edit=new(){BorderStyle=BorderStyle.None,MaxLength=160,AccessibleName="新标题"};
        private readonly Button close=Chip("×",34),cancel=Chip("取消",70),apply=Chip("保存",72,true);
        private readonly System.Windows.Forms.Timer debounce=new(){Interval=240};
        private readonly Font heading=new(Studio.Face,15,FontStyle.Bold),caption=new(Studio.Face,9),nameFont=new(Studio.Face,10);
        private readonly List<Row> rows=[];
        private sealed record Row(JsonObject Record,int Top,string Group,string Title,string Detail);
        private int generation,offset,extent,hover=-1,chosen=-1;
        private readonly StudioMotion scrollMotion,highlight;
        private int targetOffset,previousHover=-1;
        private float previousTint;
        private string errorText="",mode="";
        private JsonObject? selected;
        private bool waiting,submitting;
        internal int Count=>rows.Count;
        private int ScaleAt(int value)=>(int)Math.Round(value*DeviceDpi/96d);
        private int StartY=>ScaleAt(115);
        private int EndY=>Height-ScaleAt(mode==""?40:mode=="menu"?88:138);
        private int Maximum=>Math.Max(0,extent-(EndY-StartY));
        internal ThreadDrawer(NativeChat parent)
        {
            host=parent;
            scrollMotion=new StudioMotion(this,value=>{
                offset=Math.Clamp((int)Math.Round(value),0,Maximum);
                InvalidateRows();
            });
            highlight=new StudioMotion(this,_=>InvalidateRows());
            Visible=false;DoubleBuffered=ResizeRedraw=true;
            AccessibleName="会话抽屉";BackColor=paper;ForeColor=ivory;Font=nameFont;
            search.BackColor=edit.BackColor=surface;search.ForeColor=edit.ForeColor=ivory;
            Controls.AddRange([search,edit,close,cancel,apply]);
            close.Click+=(_,_)=>host.CloseThreads();cancel.Click+=(_,_)=>SetMode("");
            apply.Click+=async (_,_)=>await Act(mode);
            edit.KeyDown+=async (_,args)=>{
                if(args.KeyCode==Keys.Enter){args.SuppressKeyPress=true;await Act("rename");}
            };
            search.TextChanged+=(_,_)=>{generation++;SetMode("");debounce.Stop();debounce.Start();};
            debounce.Tick+=async (_,_)=>{debounce.Stop();await Search(true);};
            search.KeyDown+=HandleSearchKey;
            VisibleChanged+=(_,_)=>TrackVisibility();
            SetMode("");
        }

        internal void FocusSearch()=>search.Focus();

        private void TrackVisibility()
        {
            Application.RemoveMessageFilter(this);
            if(Visible)Application.AddMessageFilter(this);
            else{generation++;debounce.Stop();scrollMotion.Cancel();highlight.Cancel();SetMode("");}
        }

        public bool PreFilterMessage(ref Message message)
        {
            if(!Visible||!host.showingThreads)return false;
            if(message.Msg==0x100 && (Keys)message.WParam.ToInt32()==Keys.Escape){
                if(mode=="")host.CloseThreads();else SetMode("");
                return true;
            }
            if(message.Msg is 0x201 or 0x204 or 0xA1){
                var target=FromChildHandle(message.HWnd);
                if(target!=this&&(target==null||!Contains(target))&&target?.Name!="nav-history")host.CloseThreads();
            }
            if(message.Msg==0x20A&&RectangleToScreen(ClientRectangle).Contains(Cursor.Position)){
                int ticks=unchecked((short)(message.WParam.ToInt64()>>16));
                ScrollTo(targetOffset-ticks*ScaleAt(64)/120);return true;
            }
            return false;
        }

        internal void Position()
        {
            int width=Math.Min(host.Width,Math.Clamp(host.Width/3,ScaleAt(289),ScaleAt(354)));
            SetBounds((int)Math.Round((host.HistoryProgress-1)*width),0,width,host.Height);
            close.SetBounds(Width-ScaleAt(52),ScaleAt(14),ScaleAt(34),ScaleAt(34));
            search.SetBounds(ScaleAt(45),ScaleAt(71),Math.Max(1,width-ScaleAt(78)),search.PreferredHeight);
            edit.SetBounds(ScaleAt(26),Height-ScaleAt(94),Math.Max(1,width-ScaleAt(52)),edit.PreferredHeight);
            apply.SetBounds(width-ScaleAt(94),Height-ScaleAt(49),ScaleAt(76),ScaleAt(34));
            cancel.SetBounds(width-ScaleAt(177),Height-ScaleAt(49),ScaleAt(76),ScaleAt(34));
            ResetViewport();
            if(Visible)host.Arrange();
        }

        private void InvalidateRows()
        {
            Invalidate(new Rectangle(0,StartY,Width,Math.Max(0,EndY-StartY)));
        }

        private void ResetViewport()
        {
            hover=previousHover=-1;
            highlight.Cancel();
            targetOffset=Math.Clamp(offset,0,Maximum);
            scrollMotion.Set(targetOffset);
            Invalidate();
        }

        private void ScrollTo(int position)
        {
            int next=Math.Clamp(position,0,Maximum);
            if(next==targetOffset)return;
            Highlight(-1);
            targetOffset=next;
            scrollMotion.Go(next,135);
        }

        private void Highlight(int index)
        {
            if(hover==index)return;
            previousHover=hover;
            previousTint=highlight.Value;
            hover=index;
            highlight.Set(0);
            highlight.Go(1,120);
        }

        private void HandleSearchKey(object? sender,KeyEventArgs args)
        {
            if(args.KeyCode is not (Keys.Down or Keys.Up or Keys.Enter or Keys.PageUp or Keys.PageDown))return;
            args.SuppressKeyPress=true;
            if(waiting||debounce.Enabled||rows.Count==0)return;
            if(args.KeyCode==Keys.Enter){_=Open(Math.Max(0,chosen));return;}
            int pageSize=Math.Max(1,(EndY-StartY)/ScaleAt(64));
            int step=args.KeyCode switch{Keys.Down=>1,Keys.Up=>-1,Keys.PageUp=>-pageSize,_=>pageSize};
            chosen=Math.Clamp(chosen+step,0,rows.Count-1);
            int top=rows[chosen].Top, label=rows[chosen].Group==""?0:ScaleAt(34);
            if(top-label<targetOffset)ScrollTo(top-label);
            else if(top+ScaleAt(62)>targetOffset+EndY-StartY)ScrollTo(top+ScaleAt(62)-EndY+StartY);
            Highlight(chosen);
            InvalidateRows();
        }

        private void SetMode(string next)
        {
            mode=next;
            errorText="";
            cancel.Visible=apply.Visible=mode is "rename" or "delete";
            edit.Visible=mode=="rename";
            apply.Text=mode=="delete"?"删除":"保存";
            if(mode=="rename"){
                edit.Text=selected!["title"]!.ToString();
                edit.Focus();edit.SelectionStart=edit.TextLength;
            }
            if(mode==""){selected=null;if(Visible)FocusSearch();}
            if(Parent!=null)Position();
        }

        private async Task Open(int index)
        {
            if(index<0||index>=rows.Count||host.working||submitting)return;
            var record=rows[index].Record;
            await host.Run(async ()=>{
                try{await host.SelectConversation(record);}
                catch(Exception issue){errorText=issue.Message;Invalidate();}
            });
        }

        private async Task Act(string action)
        {
            if(selected==null||host.working||submitting||action is not ("delete" or "rename" or "pin"))return;
            if(action=="rename"&&string.IsNullOrWhiteSpace(edit.Text)){errorText="请填写标题";Invalidate();return;}
            var record=selected;
            submitting=true;
            try{
                await host.Run(async ()=>{
                    try{
                        await host.ChangeConversation(record,action,edit.Text);
                        if(!IsDisposed){SetMode("");await Search(false);}
                    }
                    catch(Exception issue){errorText=issue.Message;Invalidate();}
                });
            }
            finally{submitting=false;}
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing){
                Application.RemoveMessageFilter(this);debounce.Dispose();
                heading.Dispose();caption.Dispose();nameFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
