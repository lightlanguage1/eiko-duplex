using System.Diagnostics;
using System.Drawing.Drawing2D;

internal sealed partial class CommandBar
{
    // A reversible transition keeps the editor's horizontal centre and the ball's centre fixed.
    private const int TransitionMs=225;
    private readonly System.Windows.Forms.Timer motion=new(){Interval=15};
    private readonly Stopwatch elapsed=new();
    private readonly BarButton closeVoice=new("close","停止并隐藏");
    private bool previousVoice, opening, overOrb;
    private float blend,fromBlend;
    private bool voiceFold;
    private float foldTime;
    private long lastLevel;

    private void InstallMotion()
    {
        motion.Tick+=(_,_)=>AdvanceMotion();
        closeVoice.BackColor=Paper;
        closeVoice.TabStop=false;
        closeVoice.MouseEnter+=(_,_)=>HoverOrb(true);
        closeVoice.MouseLeave+=(_,_)=>HoverOrb(false);
        mark.MouseEnter+=(_,_)=>HoverOrb(true);
        mark.MouseLeave+=(_,_)=>HoverOrb(false);
        closeVoice.Click+=(_,_)=>{StopAction();Hide();};
        hints.SetToolTip(closeVoice,"停止并隐藏");
        Controls.Add(closeVoice);
        closeVoice.BringToFront();
        closeVoice.Visible=false;
    }

    private void HoverOrb(bool inside)
    {
        if(!inside && Visible && !preview){
            var local=PointToClient(MousePosition);
            inside=closeVoice.Bounds.Contains(local) || mark.Bounds.Contains(local);
        }
        overOrb=inside;
        closeVoice.Visible=inside && ShowOrb && !motion.Enabled;
    }

    private void PlaceClose()
    {
        int size=Units(18);
        closeVoice.SetBounds(mark.Right-size+Units(1),mark.Top,size,size);
        using var path=new GraphicsPath();
        path.AddEllipse(0,0,size,size);
        var old=closeVoice.Region;
        closeVoice.Region=new Region(path);
        old?.Dispose();
        closeVoice.Visible=ShowOrb && overOrb && !motion.Enabled;
    }

    private void UpdateLevel(float value)
    {
        mark.Level=value;
        if(Environment.TickCount64-lastLevel<38)return;
        lastLevel=Environment.TickCount64;
        go.SetLevel(value);
    }

    private bool TweenVoice()
    {
        bool voice=ShowOrb;
        bool changed=previousVoice!=voice;
        previousVoice=voice;
        if(!Visible || approval || expanded || quitting || (!voice && !composing && (Pending || (!microphone && Active)))){
            motion.Stop();
            blend=voice?0:1;
            return false;
        }
        if(!motion.Enabled && !changed)blend=voice?0:1;
        if(changed){
            if(!motion.Enabled)voiceFold=voice ? !IdleOrb : mark.Visible && state.Visible;
            opening=!voice;
            fromBlend=motion.Enabled ? foldTime : blend;
            StartMotion();
        }
        return motion.Enabled;
    }

    private void StartMotion()
    {
        int side=Units(voiceFold?OrbSide:RestSide);
        int width=Math.Min(Screen.FromControl(this).WorkingArea.Width-8,Units(EntryWidth));
        SetBounds(Left+Width/2-width/2-Edge,Top,width+2*Edge,side+(voiceFold?Units(36):0)+2*Edge);
        foreach(Control child in Controls)
            if(child!=prompt)child.Visible=false;
        prompt.Left=-width*2;
        prompt.Visible=opening;
        overOrb=false;
        foldTime=fromBlend;
        elapsed.Restart();
        motion.Start();
        Invalidate();
    }

    private void AdvanceMotion()
    {
        float travel=(float)elapsed.Elapsed.TotalMilliseconds/TransitionMs;
        foldTime=Math.Clamp(fromBlend+(opening?travel:-travel),0,1);
        blend=foldTime*foldTime*(3-2*foldTime);
        if(opening ? foldTime<1 : foldTime>0){dirty=true;Invalidate();return;}
        motion.Stop();
        ResizeBar();
        if(opening && ContainsFocus)prompt.Focus();
    }

    private void PaintMotion(Graphics canvas)
    {
        int side=Units(voiceFold?OrbSide:RestSide);
        int height=Units(EntryHeight);
        float span=blend;
        int width=(int)Math.Round(side+(Width-2*Edge-side)*span);
        int center=Edge+(int)Math.Round((side+(voiceFold && microphone?0:(height-side)*span))/2f);
        var band=new Rectangle((Width-width)/2,center-height/2,width,height);
        if(blend>=.72f)PaintCapsule(canvas,band,false);
        else{
            string mode=voiceFold ? OrbMode : "idle";
            AdvanceLight(mode);
            GlassOrb.DrawFold(canvas,band,blend,new(Phase,energy,pigment,mode){Side=side});
        }
        if(voiceFold && blend<.78f)PaintLowerPill(canvas,side+Edge-Units(6));
        if(blend>.62f)PaintHint(canvas,band);
    }

    private void PaintLowerPill(Graphics canvas,int top)
    {
        int width=PillWidth();
        var area=new Rectangle((Width-width)/2,top,width,Units(30));
        using var path=BarButton.Round(area,area.Height/2);
        using var background=new SolidBrush(Color.FromArgb((int)(255*Math.Clamp(1-blend/.78f,0,1)),Paper));
        canvas.FillPath(background,path);
        var ink=Color.FromArgb((int)(255*Math.Clamp(1-blend/.78f,0,1)),Ink);

        using var fill=new SolidBrush(ink);
        using var format=new StringFormat{LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
        canvas.DrawString(PillText(),state.Font,fill,new Rectangle(area.Left+Units(9),top,width-Units(39),area.Height),format);
        canvas.FillEllipse(fill,area.Right-Units(24),top+Units(6),Units(18),Units(18));
        using var square=new SolidBrush(Color.FromArgb(ink.A,Paper));
        canvas.FillRectangle(square,area.Right-Units(18),top+Units(12),Units(6),Units(6));
    }

    private void PaintHint(Graphics canvas,Rectangle band)
    {
        var labelColor=prompt.TextLength>0?Ink:Muted;
        using var brush=new SolidBrush(Color.FromArgb((int)(255*Math.Clamp((blend-.62f)/.38f,0,1)),labelColor));
        using var format=new StringFormat{FormatFlags=StringFormatFlags.NoWrap,Trimming=StringTrimming.EllipsisCharacter};
        canvas.DrawString(prompt.TextLength>0?prompt.Text:microphone?"说话或输入":"控制电脑",Font,brush,
            new RectangleF(band.Left+Units(13),band.Top+Units(8),band.Width-Units(Active?78:56),Units(22)),format);
        float opacity=Math.Clamp((blend-.7f)/.3f,0,1);
        if(opacity<=0)return;
        using var pen=new Pen(Color.FromArgb((int)(opacity*235),Ink),Units(1)+.5f);
        int right=band.Right-Units(17),middle=band.Top+band.Height/2;
        if(voiceFold){
            using var fill=new SolidBrush(pen.Color);
            canvas.FillEllipse(fill,right-Units(10),middle-Units(10),Units(20),Units(20));
            using var cutout=new SolidBrush(Color.FromArgb(pen.Color.A,Paper));
            canvas.FillRectangle(cutout,right-Units(4),middle-Units(4),Units(8),Units(8));
            for(int i=0;i<4;i++)canvas.DrawLine(pen,right-Units(36+i*4),middle-Units(2),right-Units(36+i*4),middle+Units(2));
        }else{
            canvas.DrawEllipse(pen,right-Units(2),middle-Units(6),Units(4),Units(9));
            canvas.DrawArc(pen,right-Units(5),middle-Units(5),Units(10),Units(10),0,180);
        }
    }
}
