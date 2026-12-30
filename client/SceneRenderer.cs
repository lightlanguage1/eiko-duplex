using static NativeComposition;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

/// <summary>One premultiplied desktop surface. Pixel buffers only change allocation on resize.</summary>
internal sealed class SceneRenderer : IDisposable
{
    private nint device;
    private Bitmap? frame;
    private const PixelFormat Format=PixelFormat.Format32bppPArgb;
    internal bool Active => device!=0;

    internal bool Attach(nint window)
    {
        try {device=eiko_create(window);}
        catch(Exception error) when(error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){
            System.Diagnostics.Trace.TraceWarning(error.Message);
        }
        return Active;
    }

    internal Bitmap Render(Size size,Action<Graphics> paint)
    {
        if(frame?.Size!=size){
            frame?.Dispose();
            frame=new Bitmap(size.Width,size.Height,Format);
        }
        using var canvas=Graphics.FromImage(frame);
        canvas.Clear(Color.Transparent);
        canvas.SmoothingMode=SmoothingMode.AntiAlias;
        canvas.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        paint(canvas);
        return frame;
    }

    internal bool Present()
    {
        if(!Active || frame==null)return false;
        var bits=frame.LockBits(new Rectangle(Point.Empty,frame.Size),ImageLockMode.ReadOnly,Format);
        try {return eiko_present(device,bits.Scan0,bits.Width,bits.Height,bits.Stride)==1;}
        finally {frame.UnlockBits(bits);}
    }

    public void Dispose()
    {
        if(device!=0)eiko_destroy(device);
        device=0;
        frame?.Dispose();
        frame=null;
    }
}
