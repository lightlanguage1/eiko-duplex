using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal sealed partial class CommandBar
{
    // Capture the native renderer, never read the user's screen.
    internal static int PreviewMotion()
    {
        using var bar=new CommandBar(true){Opacity=0};
        bar.Show();
        Application.DoEvents();
        using var stream=File.Create(Path.Combine(AppContext.BaseDirectory,"preview.bgra"));
        using var pixels=new Bitmap(336,136,PixelFormat.Format32bppArgb);
        var clock=Stopwatch.StartNew();
        var steps=new Queue<(int time,Action change)>([
            (400,bar.FoldOnBlur),(1600,bar.OpenComposer),
            (2310,()=>{bar.microphone=true;bar.Collapse();}),
            (3100,()=>{bar.ready=true;bar.Status("聆听中");}),
            (4600,bar.OpenComposer),(5700,bar.Collapse),(6980,bar.StopAction)
        ]);
        for(int index=0;index<230;index++){
            while(clock.ElapsedMilliseconds<index*1000/30){Application.DoEvents();Thread.Sleep(2);}
            while(steps.TryPeek(out var next) && next.time<=clock.ElapsedMilliseconds)steps.Dequeue().change();
            Application.DoEvents();
            bar.SaveMotionFrame(stream,pixels);
        }
        return 0;
    }

    private void SaveMotionFrame(Stream stream,Bitmap bitmap)
    {
        var rendered=renderer.Render(ClientSize,PaintFrame);
        using(var canvas=Graphics.FromImage(bitmap)){
            canvas.Clear(Color.FromArgb(35,42,56));
            canvas.DrawImageUnscaled(rendered,(bitmap.Width-rendered.Width)/2,10);
        }
        var area=bitmap.LockBits(new Rectangle(Point.Empty,bitmap.Size),ImageLockMode.ReadOnly,bitmap.PixelFormat);
        try{
            byte[] bytes=new byte[area.Stride*area.Height];
            Marshal.Copy(area.Scan0,bytes,0,bytes.Length);
            stream.Write(bytes);
        }finally{bitmap.UnlockBits(area);}
    }
}
