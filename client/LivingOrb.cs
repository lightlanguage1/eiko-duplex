/// <summary>Hit target and input envelope for the composited orb.</summary>
internal sealed class LivingOrb : Control
{
    internal float Level;
    internal bool Busy;
    internal LivingOrb()
    {
        TabStop=false;
        DoubleBuffered=true;
        AccessibleName="打开语音输入";
        Cursor=Cursors.Hand;
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        GlassOrb.Draw(args.Graphics,ClientRectangle,Environment.TickCount64%60000/1000f,Level,Busy?"working":"listening");
    }
}
