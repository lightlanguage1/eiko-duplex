using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

/// <summary>
/// Dark scrollbar for a native RichEdit. The editor owns scrolling, wrapping, selection and copy.
/// Its Win32 scrollbar sits beyond the clipped viewport; the rail reads the same SCROLLINFO.
/// O(1) per scroll/layout event, independent of the document length. No polling.
/// </summary>
internal sealed class StudioScroll:Panel
{
    private const int ScrollVertical=1,ScrollBarWidth=2;
    private const int ScrollMessage=0x115,WheelMessage=0x20A,SetScrollPoint=0x0400+222;
    private const int ThumbPosition=4,ScrollTop=6,ScrollBottom=7;
    private const int QueryRangePagePosition=7;
    private readonly RichTextBox editor;
    private readonly Panel viewport=new(){Dock=DockStyle.Fill,TabStop=false};
    private readonly ScrollRail rail;
    private readonly ClientClip clip=new();
    private bool refreshQueued;
    private int maximum;
    private readonly record struct Placement(Rectangle Bounds,DockStyle Dock,AnchorStyles Anchor,int Order);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollInfo
    {
        internal int Size,Flags,Minimum,Maximum,Page,Position,Track;
    }

    [DllImport("user32.dll")]
    private static extern bool GetScrollInfo(IntPtr window,int bar,ref ScrollInfo metrics);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index,uint dpi);
    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window,int message,IntPtr parameter,IntPtr payload);
    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern IntPtr SendPosition(IntPtr window,int message,IntPtr parameter,ref Point pixels);

    /// <summary>Attach after adding to the parent. Use the result for manual Bounds or Visible changes.</summary>
    internal static StudioScroll Attach(RichTextBox reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var parent=reader.Parent??throw new InvalidOperationException("请先将阅读控件加入容器。");
        if(parent.Parent is StudioScroll attached && attached.editor==reader)return attached;
        var placement=new Placement(reader.Bounds,reader.Dock,reader.Anchor,parent.Controls.GetChildIndex(reader));
        var container=new StudioScroll(reader);
        parent.SuspendLayout();
        try{
            container.Mount(parent,placement);
            container.BindEditor();
            return container;
        }
        finally{parent.ResumeLayout(true);}
    }

    private StudioScroll(RichTextBox reader)
    {
        editor=reader;
        TabStop=false;TabIndex=reader.TabIndex;
        BackColor=viewport.BackColor=reader.BackColor;
        rail=new ScrollRail(ScrollTo,ForwardWheel){BackColor=reader.BackColor};
        Controls.AddRange([viewport,rail]);
    }

    private void Mount(Control parent,Placement placement)
    {
        Margin=editor.Margin;
        MinimumSize=editor.MinimumSize;MaximumSize=editor.MaximumSize;
        editor.MinimumSize=editor.MaximumSize=Size.Empty;
        Bounds=placement.Bounds;
        var grid=parent as TableLayoutPanel;
        var cell=grid?.GetCellPosition(editor);
        int rows=grid?.GetRowSpan(editor)??1,columns=grid?.GetColumnSpan(editor)??1;
        if(editor.IsHandleCreated)PreservePosition();else ConfigureEditor();
        viewport.Controls.Add(editor);
        if(grid!=null && cell.HasValue){
            grid.Controls.Add(this,cell.Value.Column,cell.Value.Row);
            grid.SetColumnSpan(this,columns);grid.SetRowSpan(this,rows);
        }else parent.Controls.Add(this);
        parent.Controls.SetChildIndex(this,placement.Order);
        if(placement.Dock==DockStyle.None)Anchor=placement.Anchor;
        else Dock=placement.Dock;
    }

    private void ConfigureEditor()
    {
        editor.Dock=DockStyle.None;
        editor.Anchor=AnchorStyles.Left|AnchorStyles.Top;
        editor.WordWrap=true;
        editor.BorderStyle=BorderStyle.None;
        editor.ScrollBars=RichTextBoxScrollBars.ForcedVertical;
    }

    private void PreservePosition()
    {
        var previous=ReadScroll();
        int start=editor.SelectionStart,count=editor.SelectionLength;
        ConfigureEditor();
        editor.Select(start,count);
        if(previous.Position<=0)return;
        void Restore(object? sender,EventArgs args)
        {
            editor.HandleCreated-=Restore;
            editor.BeginInvoke(()=>{
                if(!editor.IsDisposed&&editor.IsHandleCreated)SetNativePosition(previous.Position);
            });
        }
        if(editor.IsHandleCreated)Restore(null,EventArgs.Empty);
        else editor.HandleCreated+=Restore;
    }

    private void BindEditor()
    {
        viewport.Resize+=(_,_)=>ArrangeEditor();
        editor.HandleCreated+=(_,_)=>clip.Bind(editor.Handle);
        editor.HandleDestroyed+=(_,_)=>clip.Detach();
        if(editor.IsHandleCreated)clip.Bind(editor.Handle);
        editor.HandleCreated+=(_,_)=>ArrangeEditor();
        editor.VisibleChanged+=(_,_)=>QueueRefresh();
        editor.FontChanged+=(_,_)=>QueueRefresh();
        editor.TextChanged+=(_,_)=>QueueRefresh();
        editor.VScroll+=(_,_)=>QueueRefresh();
        editor.ContentsResized+=(_,_)=>QueueRefresh();
        editor.MouseWheel+=(_,_)=>QueueRefresh();
        editor.MouseEnter+=(_,_)=>rail.Reveal();
        editor.GotFocus+=(_,_)=>rail.Reveal();
        editor.KeyUp+=(_,_)=>QueueRefresh();
        editor.BackColorChanged+=(_,_)=>BackColor=viewport.BackColor=rail.BackColor=editor.BackColor;
        DpiChangedAfterParent+=(_,_)=>ArrangeEditor();
        HandleCreated+=(_,_)=>ArrangeEditor();
        HandleDestroyed+=(_,_)=>refreshQueued=false;
        VisibleChanged+=(_,_)=>QueueRefresh();
        ArrangeEditor();
    }

    private void ArrangeEditor()
    {
        if(IsDisposed||Disposing||editor.IsDisposed)return;
        int border=GetSystemMetricsForDpi(ScrollBarWidth,(uint)DeviceDpi);
        rail.Width=Math.Max(12,border);
        editor.SetBounds(0,0,viewport.ClientSize.Width+border,viewport.ClientSize.Height);
        QueueRefresh();
    }

    private void QueueRefresh()
    {
        if(refreshQueued||!IsHandleCreated||IsDisposed||Disposing||!Visible)return;
        refreshQueued=true;
        BeginInvoke(()=>{
            refreshQueued=false;
            if(!IsDisposed&&!Disposing&&Visible)RefreshRange();
        });
    }

    private ScrollInfo ReadScroll()
    {
        var metrics=new ScrollInfo{Size=Marshal.SizeOf<ScrollInfo>(),Flags=QueryRangePagePosition};
        if(!editor.IsHandleCreated||editor.IsDisposed)return default;
        return GetScrollInfo(editor.Handle,ScrollVertical,ref metrics)?metrics:default;
    }

    private void RefreshRange()
    {
        var metrics=ReadScroll();
        int span=Math.Max(0,metrics.Maximum-metrics.Minimum+1);
        maximum=metrics.Page>0?Math.Max(0,span-metrics.Page):0;
        rail.SetRange(maximum,metrics.Page,metrics.Position-metrics.Minimum);
    }

    private void ForwardWheel(int delta)
    {
        if(!editor.IsHandleCreated||editor.IsDisposed)return;
        SendMessage(editor.Handle,WheelMessage,(IntPtr)(delta<<16),IntPtr.Zero);
        QueueRefresh();
    }

    private void ScrollTo(double proportion)
    {
        if(maximum<=0||!editor.IsHandleCreated||editor.IsDisposed)return;
        int desired=(int)Math.Round(Math.Clamp(proportion,0,1)*maximum);
        if(desired==0||desired==maximum)
            SendMessage(editor.Handle,ScrollMessage,(IntPtr)(desired==0?ScrollTop:ScrollBottom),IntPtr.Zero);
        else SetNativePosition(desired);
        RefreshRange();
    }

    private void SetNativePosition(int desired)
    {
        if(desired<=ushort.MaxValue){
            SendMessage(editor.Handle,ScrollMessage,(IntPtr)((desired<<16)|ThumbPosition),IntPtr.Zero);
            return;
        }
        var point=new Point(0,desired);
        SendPosition(editor.Handle,SetScrollPoint,IntPtr.Zero,ref point);
    }

    /// <summary>Exercise the production drag calculation on a private, unshown RichEdit.</summary>
    internal static void VerifyScroll()
    {
        using var frame=new Panel{Size=new Size(450,240)};
        var sample=new RichTextBox{Dock=DockStyle.Fill,ReadOnly=true,Text=string.Concat(
            Enumerable.Range(1,170).Select(line=>$"验证段落 {line}  ·  保持选区\n"))};
        frame.Controls.Add(sample);
        var host=Attach(sample);
        frame.CreateControl();
        _=sample.Handle;
        sample.Select(0,4);
        string selected=sample.SelectedText;
        host.VerifyDrag(sample,selected);
        frame.Size=new Size(580,360);
        frame.PerformLayout();
        host.VerifyDrag(sample,selected);
    }

    private void VerifyDrag(RichTextBox sample,string selected)
    {
        ArrangeEditor();
        RefreshRange();
        if(maximum<4)throw new IOException($"滚动范围异常 {maximum}，高度 {sample.ClientSize.Height}");
        ScrollTo(0);
        rail.DragToFraction(.5);
        int middle=ReadScroll().Position;
        if(middle<=0||middle>=maximum||sample.SelectedText!=selected)
            throw new IOException($"滚动定位或选区丢失：{middle}/{maximum}");
        rail.DragToFraction(1);
        if(ReadScroll().Position<=middle||sample.SelectedText!=selected)
            throw new IOException("拖动到底部或保持选区失败");
        ScrollTo(0);
        if(ReadScroll().Position!=0)throw new IOException("无法滚回顶部");
    }

    /// <summary>WM_PRINT otherwise includes non-client arrows outside the viewport's client area.</summary>
    private sealed class ClientClip:NativeWindow
    {
        private const int Print=0x0317,NonClient=0x0002;

        internal void Bind(IntPtr handle)
        {
            if(handle==Handle)return;
            Detach();AssignHandle(handle);
        }

        internal void Detach(){if(Handle!=IntPtr.Zero)ReleaseHandle();}

        protected override void WndProc(ref Message message)
        {
            if(message.Msg==Print)
                message.LParam=(IntPtr)(message.LParam.ToInt64()&~NonClient);
            base.WndProc(ref message);
        }
    }

    private sealed class ScrollRail:Control
    {
        private const int IdleDelay=1050,FadeIn=110,FadeOut=300,HoverTime=145,PressTime=85;
        private readonly Action<double> move;
        private readonly Action<int> wheel;
        private readonly StudioMotion opacity,hover,press;
        private readonly System.Windows.Forms.Timer idle=new(){Interval=IdleDelay};
        private int maximum,page,position;
        private int? grip;
        private bool over;

        internal ScrollRail(Action<double> move,Action<int> wheel)
        {
            this.move=move;this.wheel=wheel;
            Dock=DockStyle.Right;TabStop=false;
            DoubleBuffered=ResizeRedraw=true;
            SetStyle(ControlStyles.Selectable,false);
            AccessibleName="阅读滚动条";AccessibleRole=AccessibleRole.ScrollBar;
            opacity=new StudioMotion(this,_=>Invalidate());
            hover=new StudioMotion(this,_=>Invalidate());
            press=new StudioMotion(this,_=>Invalidate());
            idle.Tick+=(_,_)=>FadeWhenIdle();
            VisibleChanged+=(_,_)=>{if(Visible)Reveal();else ResetSurface();};
            HandleDestroyed+=(_,_)=>ResetSurface();
        }

        internal void SetRange(int limit,int visible,int offset)
        {
            int next=Math.Clamp(offset,0,limit);
            if((maximum,page,position)==(limit,visible,next))return;
            bool reveal=maximum==0||position!=next||page!=visible;
            (maximum,page,position)=(limit,visible,next);
            if(limit==0)ResetSurface();
            else if(reveal)Reveal();
            Invalidate();
        }

        // The thumb never lags behind the native position. Only its paint is animated.
        internal void Reveal()
        {
            if(IsDisposed||Disposing||!Visible||maximum<=0||Travel<=0)return;
            idle.Stop();
            if(opacity.Value<1)opacity.Go(1,FadeIn);
            else if(opacity.Running)opacity.Cancel();
            if(!over&&!grip.HasValue)idle.Start();
        }

        private void FadeWhenIdle()
        {
            idle.Stop();
            if(!over&&!grip.HasValue)opacity.Go(0,FadeOut);
        }

        private void ResetSurface()
        {
            if(Disposing||IsDisposed)return;
            idle.Stop();
            grip=null;over=false;
            opacity.Set(0);hover.Set(0);press.Set(0);
        }

        private void SetHover(bool inside)
        {
            over=inside;
            hover.Go(inside||grip.HasValue?1:0,HoverTime);
            Reveal();
        }

        private void EndDrag()
        {
            if(!grip.HasValue)return;
            grip=null;
            press.Go(0,HoverTime);
            SetHover(over);
        }

        private int Inset=>Math.Max(2,DeviceDpi*3/96);
        private int Span=>Math.Max(0,Height-2*Inset);
        private int Extent=>Math.Min(Span,Math.Max(DeviceDpi*32/96,(int)((long)Span*page/Math.Max(1,maximum+page))));
        private int Travel=>Span-Extent;
        private int Start=>Inset+(int)Math.Round((double)Travel*position/Math.Max(1,maximum));

        protected override void OnPaint(PaintEventArgs args)
        {
            if(maximum<=0||Travel<=0||Width<2)return;
            float alpha=SystemInformation.HighContrast?1:opacity.Value;
            if(alpha<=0)return;
            var canvas=args.Graphics;
            canvas.SmoothingMode=SmoothingMode.AntiAlias;
            float width=Math.Clamp(Width*(.27f+.16f*hover.Value+.075f*press.Value),2f,(float)Width);
            float center=Width*.5f;
            using var track=new Pen(Color.FromArgb((int)(42*hover.Value*alpha),255,255,255));
            if(hover.Value>0)canvas.DrawLine(track,center,Inset,center,Height-Inset);
            var baseColor=StudioMotion.Mix(Color.FromArgb(106,106,116),Color.FromArgb(185,183,182),hover.Value);
            var color=SystemInformation.HighContrast?(BackColor.GetBrightness()>.5f?Color.Black:Color.White):
                StudioMotion.Mix(baseColor,Color.FromArgb(255,116,76),press.Value);
            using var thumb=new Pen(Color.FromArgb((int)(255*alpha),color),width)
                {StartCap=LineCap.Round,EndCap=LineCap.Round};
            canvas.DrawLine(thumb,center,Start+width/2,center,Start+Extent-width/2);
        }

        private void BeginDrag(int coordinate)
        {
            int distance=coordinate-Start;
            grip=distance>=0&&distance<Extent?distance:Extent/2;
            Reveal();
            hover.Go(1,PressTime);
            press.Go(1,PressTime);
            MoveDrag(coordinate);
        }

        private void MoveDrag(int coordinate)
        {
            if(grip.HasValue&&Travel>0)
                move((coordinate-Inset-grip.Value)/(double)Travel);
        }

        internal void DragToFraction(double distance)
        {
            BeginDrag(Start+Extent/2);
            MoveDrag(Inset+(int)Math.Round(Travel*distance)+grip!.Value);
            EndDrag();
        }

        protected override void OnMouseDown(MouseEventArgs args)
        {
            base.OnMouseDown(args);
            if(args.Button!=MouseButtons.Left||Travel<=0||maximum==0)return;
            BeginDrag(args.Y);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            base.OnMouseMove(args);
            if(args.Button==MouseButtons.Left)MoveDrag(args.Y);
        }

        protected override void OnMouseEnter(EventArgs args){base.OnMouseEnter(args);SetHover(true);}
        protected override void OnMouseLeave(EventArgs args){base.OnMouseLeave(args);SetHover(false);}
        protected override void OnMouseUp(MouseEventArgs args){base.OnMouseUp(args);EndDrag();}
        protected override void OnMouseCaptureChanged(EventArgs args)
        {
            base.OnMouseCaptureChanged(args);
            if(!Capture)EndDrag();
        }
        protected override void OnMouseWheel(MouseEventArgs args)
        {
            if(args is HandledMouseEventArgs handled)handled.Handled=true;
            wheel(args.Delta);
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed)idle.Dispose();
            base.Dispose(disposing);
        }
    }
}
