using System.Runtime.InteropServices;

internal sealed partial class CommandBar
{
    private const int FocusCheckMs=50;
    private const int LeftButton=1, RightButton=2, ButtonDown=0x8000;
    private readonly System.Windows.Forms.Timer focusWatch=new(){Interval=FocusCheckMs};
    private bool pointerPressed;

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);

    /// <summary>Observe button edges only while expanded. No hook or injected input. O(1).</summary>
    private void BindOutsideFocus()
    {
        Deactivate+=(_,_)=>FoldOnBlur();
        focusWatch.Tick+=(_,_)=>CheckOutsideFocus();
        VisibleChanged+=(_,_)=>focusWatch.Enabled=Visible && !preview;
    }

    /// <summary>Also fold when a non-activating window receives the outside press.</summary>
    private void CheckOutsideFocus()
    {
        if(quitting || Resting || approval || settings.Visible || !Enabled)return;
        bool pressed=((GetAsyncKeyState(LeftButton)|GetAsyncKeyState(RightButton))&ButtonDown)!=0;
        bool outsidePress=pressed && !pointerPressed && !Bounds.Contains(MousePosition);
        pointerPressed=pressed;
        nint foreground=GetForegroundWindow();
        if(outsidePress || (foreground!=0 && foreground!=Handle && !ContainsFocus))FoldOnBlur();
    }
}
