/// <summary>Restartable reader transitions on the shared UI clock. Snap to rest when hidden.</summary>
internal sealed class ReaderTween
{
    private readonly Control owner;
    private readonly StudioMotion motion;
    internal bool Running=>motion.Running;

    internal ReaderTween(Control owner,Action<double> update)
    {
        this.owner=owner;
        motion=new StudioMotion(owner,amount=>update(amount),1);
        owner.VisibleChanged+=(_,_)=>{
            if(!owner.IsDisposed&&!owner.Disposing&&!owner.Visible&&Running)motion.Set(1);
        };
    }

    internal void Play(int milliseconds)
    {
        if(owner.IsDisposed||owner.Disposing)return;
        if(!owner.Visible||SystemInformation.HighContrast){motion.Set(1);return;}
        motion.Set(0);motion.Go(1,milliseconds);
    }

    internal static Color Blend(Color initial,Color final,double progress)
        =>StudioMotion.Mix(initial,final,(float)progress);
}

/// <summary>Slide the actual child HWND within a clipping viewport. Do not rewrap text every frame.</summary>
internal sealed class ReaderSlide:Panel
{
    private readonly Control content;
    private readonly ReaderTween motion;
    private int start;
    internal bool AtRest=>!motion.Running&&content.Left==0;

    internal ReaderSlide(Control content,Color paper)
    {
        this.content=content;
        Dock=DockStyle.Fill;BackColor=paper;
        content.Dock=DockStyle.None;
        Controls.Add(content);
        content.Size=ClientSize;
        Resize+=(_,_)=>content.Size=ClientSize;
        motion=new ReaderTween(this,Slide);
    }

    internal void Reveal(int direction)
    {
        start=direction*DeviceDpi*25/96;
        motion.Play(175);
    }

    private void Slide(double phase)
    {
        int left=(int)Math.Round(start*(1-phase));
        if(content.Left!=left)content.Left=left;
    }
}

internal sealed partial class NativeLibrary
{
    private ReaderSlide listSlide=null!,paperSlide=null!,marginSlide=null!;
    private ReaderTween hoverMotion=null!,selectionMotion=null!;
    private int hovered=-1,leaving=-1,chosen=-1;
    private double hoverProgress=1,choiceProgress=1;
    private readonly ToolTip readerHint=new(){InitialDelay=480,ReshowDelay=100};

    private void BuildSurfaces()
    {
        var document=new Panel{BackColor=Paper,Size=new Size(620,530)};
        document.Controls.AddRange([article,viewer,actions]);
        listSlide=new ReaderSlide(rows,Paper);
        paperSlide=new ReaderSlide(document,Paper);
        marginSlide=new ReaderSlide(margin,Paper);
        indexPane.Panel1.Controls.Add(listSlide);
        indexPane.Panel2.Controls.Add(paperSlide);
        readingPane.Panel1.Controls.Add(indexPane);
        readingPane.Panel2.Controls.Add(marginSlide);
        readingPane.Panel2Collapsed=true;
    }

    private void BindMotion()
    {
        hoverMotion=new ReaderTween(rows,progress=>{
            hoverProgress=progress;
            InvalidateEntry(leaving);InvalidateEntry(hovered);
        });
        selectionMotion=new ReaderTween(rows,progress=>{
            choiceProgress=progress;InvalidateEntry(chosen);
        });
        rows.MouseMove+=(_,args)=>HoverEntry(rows.IndexFromPoint(args.Location));
        rows.MouseLeave+=(_,_)=>HoverEntry(-1);
        rows.SelectedIndexChanged+=(_,_)=>{
            chosen=rows.SelectedIndex;
            if(!restoring&&chosen>=0)selectionMotion.Play(155);
            else choiceProgress=1;
        };
        readerHint.SetToolTip(query,"Ctrl + F 查找，Enter 搜索");
        readerHint.SetToolTip(showMargin,"切换阅读与随文讨论，Esc 返回");
        readerHint.SetToolTip(showIndex,"打开或收起目录，Ctrl + F 查找");
        Disposed+=(_,_)=>readerHint.Dispose();
    }

    private void HoverEntry(int index)
    {
        if(index==hovered)return;
        InvalidateEntry(leaving);
        leaving=hovered;hovered=index;
        rows.Cursor=index>=0?Cursors.Hand:Cursors.Default;
        string title=index>=0&&index<rows.Items.Count&&rows.Items[index] is Entry row?row.Title:"";
        readerHint.SetToolTip(rows,title);
        hoverMotion.Play(125);
    }

    private void InvalidateEntry(int index)
    {
        if(!rows.IsHandleCreated||rows.IsDisposed||index<0||index>=rows.Items.Count)return;
        Rectangle area=rows.GetItemRectangle(index);
        if(area.IntersectsWith(rows.ClientRectangle))rows.Invalidate(area);
    }

    private void ChooseLayout(ReadingLayout next)
    {
        if(layout==next)return;
        var previous=layout;
        layout=next;
        ArrangeReader();
        if(next==ReadingLayout.Index)listSlide.Reveal(-1);
        else if(next==ReadingLayout.Discussion)marginSlide.Reveal(1);
        else paperSlide.Reveal(previous==ReadingLayout.Index?1:-1);
    }

    private double HoverLevel(int index)=>index==hovered?hoverProgress:index==leaving?1-hoverProgress:0;
    private Color EntrySurface(int index,bool selected)
    {
        if(selected)return ReaderTween.Blend(Fog,Color.FromArgb(57,38,33),index==chosen?choiceProgress:1);
        return ReaderTween.Blend(Fog,Color.FromArgb(44,45,50),HoverLevel(index));
    }

    protected override bool ProcessCmdKey(ref Message message,Keys keyData)
    {
        if(keyData==(Keys.Control|Keys.F)){
            ToggleIndex(true);query.SelectAll();return true;
        }
        if(keyData!=Keys.Escape||layout==ReadingLayout.Index)return base.ProcessCmdKey(ref message,keyData);
        if(layout==ReadingLayout.Discussion)ToggleDiscussion(false);else ToggleIndex(true);
        return true;
    }
}
