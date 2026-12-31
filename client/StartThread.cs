/// <summary>Inline conversation entry, with shortcuts to real paper and experiment views.</summary>
internal sealed class StartThread:Panel
{
    internal event Action<string>? Selected;
    private readonly Button replay=Shortcut("实验回放"),paper=Shortcut("打开论文"),talk=Shortcut("语音");
    internal StartThread()
    {
        DoubleBuffered=ResizeRedraw=true;BackColor=Studio.Black;
        Controls.AddRange([talk,replay,paper]);
        replay.Click+=(_,_)=>Selected?.Invoke("experiment");
        paper.Click+=(_,_)=>Selected?.Invoke("paper");
        talk.Click+=(_,_)=>Selected?.Invoke("voice");
    }
    private static Button Shortcut(string label)=>new StudioButton{
        Text=label,AccessibleName=label,BackColor=Studio.Surface,ForeColor=Studio.Text,Cursor=Cursors.Hand,
        Font=new Font(Studio.Face,9.5f),FlatStyle=FlatStyle.Flat};
    internal void PlaceButtons(int width)
    {
        int unit(int n)=>n*DeviceDpi/96;
        int top=(Height-unit(36))/2;
        replay.SetBounds(width-unit(98),top,unit(96),unit(36));
        paper.SetBounds(width-unit(203),top,unit(96),unit(36));
        talk.SetBounds(width-unit(276),top,unit(64),unit(36));
        talk.Visible=width>=unit(515);
        paper.Visible=width>=unit(425);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;float scale=DeviceDpi/96f;
        Studio.Wing(g,0,Height/2-7*scale,39*scale,Studio.Orange);
        Studio.Label(g,"新对话",new Rectangle((int)(53*scale),0,(int)(119*scale),Height),
            25*scale,Studio.Text,FontStyle.Bold);
    }
}
