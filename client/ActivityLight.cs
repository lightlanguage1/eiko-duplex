using System.Diagnostics;
using System.Drawing.Drawing2D;
internal sealed partial class CommandBar
{
    private readonly Stopwatch timeline=Stopwatch.StartNew();
    private long submitted=-1000, lastTint;
    private float pigment;
    private const int GlowMs=160, PigmentMs=150, EnergyMs=100;
    private float Phase=>(float)timeline.Elapsed.TotalSeconds;
    private bool Working=>running.Count>0 || actionTitle.Length>0;
    private bool Glowing=>timeline.ElapsedMilliseconds-submitted<GlowMs*2;

    private void SignalSubmit()
    {
        submitted=timeline.ElapsedMilliseconds;
        dirty=true;
    }

    private void AdvanceLight(string mode)
    {
        long now=timeline.ElapsedMilliseconds;
        float step=Math.Clamp(now-lastTint,1,66);
        lastTint=now;
        float target=mode=="speaking" ? (audio?.PlaybackLevel ?? 0) : mark.Level;
        energy+=(target-energy)*Math.Min(1,step/EnergyMs);
        pigment+=((mode=="idle"?0:1)-pigment)*Math.Min(1,step/PigmentMs);
    }

    private void DrawSubmission(Graphics canvas)
    {
        if(!Glowing || rim.IsEmpty)return;
        float t=(timeline.ElapsedMilliseconds-submitted)/(float)GlowMs;
        int alpha=(int)(220*Math.Clamp(1-Math.Abs(1-t),0,1));
        int width=Math.Min(Units(120),rim.Width-Units(16));
        var rect=new Rectangle(rim.X+(rim.Width-width)/2,rim.Bottom-Units(3),width,Units(2));
        using var light=new LinearGradientBrush(rect,Color.Transparent,Color.Transparent,0f);
        light.InterpolationColors=new ColorBlend{
            Colors=[Color.Transparent,Color.FromArgb(alpha,85,177,253),Color.Transparent],
            Positions=[0,.5f,1]};
        canvas.FillRectangle(light,rect);
    }

    private static readonly float[] MaskStops=[0,.25f,.5f,.75f,1];
    private static readonly int[][] TitleMasks=[[0,156,216,156,0],[216,156,0,0,0],[0,0,0,156,216]];
    private static readonly int[] PulsePeaks=[1200,533,1867];
    private const int PulsePeriod=3600, PulseRamp=533;
    private long titleStarted;
    private string? animatedTitle;

    /// <summary>Fixed glyph positions with three overlapping, independently dimmed masks.</summary>
    private void PaintWorkingTitle(Graphics canvas,Control label)
    {
        var area=label.Bounds;
        if(area.Width<1 || area.Height<1)return;
        long now=timeline.ElapsedMilliseconds;
        if(animatedTitle!=label.Text){
            animatedTitle=label.Text;
            titleStarted=now;
        }
        using var format=new StringFormat { LineAlignment=StringAlignment.Center,
            Alignment=label==progress?StringAlignment.Center:StringAlignment.Near,
            Trimming=StringTrimming.EllipsisCharacter, FormatFlags=StringFormatFlags.NoWrap };
        int time=(int)((now-titleStarted)%PulsePeriod);
        using var ink=new LinearGradientBrush(area,Ink,Ink,0f) { WrapMode=WrapMode.TileFlipX };
        for(int i=0;i<TitleMasks.Length;i++){
            float fade=1-.58f*Math.Max(0,1-Math.Abs(time-PulsePeaks[i])/(float)PulseRamp);
            ink.InterpolationColors=new ColorBlend{
                Colors=TitleMasks[i].Select(alpha=>Color.FromArgb((int)Math.Round(alpha*fade),Color.Black)).ToArray(),
                Positions=MaskStops};
            canvas.DrawString(label.Text,label.Font,ink,area,format);
        }
    }
}
