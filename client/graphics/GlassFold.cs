using System.Drawing.Imaging;
using System.Numerics;
using static System.MathF;

internal static partial class GlassOrb
{
    private static readonly float[] Stops=[0,.18f,.32f,.5f,.68f,.85f,1];
    private static readonly int[] Pigment=[0xEAFFFC,0x88F8DF,0x43E5DC,0x38BDE6,0x5288F9,0x8163E7,0xCAB8FF];
    private static readonly int[] Energy=[0xFFF7D8,0xFFF0B7,0x7BFFE3,0x15F1D4,0x16AEE8,0x5551EB,0x9A7CFF];
    private static Vector3 Rgb(int value)=>new(value>>16,value>>8&255,value&255);

    private static Vector3 Ramp(int[] colors,float height)
    {
        int index=1;
        while(index<Stops.Length-1 && height>Stops[index])index++;
        float amount=(height-Stops[index-1])/(Stops[index]-Stops[index-1]);
        return Vector3.Lerp(Rgb(colors[index-1]),Rgb(colors[index]),amount);
    }

    private static Vector3 Tint(Vector2 point,Surface surface,Motion motion)
    {
        float height=ClampUnit(.5f+.43f*point.Y+.18f*point.X);
        float wave=.5f+.5f*Cos(Atan2(point.Y,point.X)*2-motion.Drift*2.2f);
        Vector3 body=Vector3.Lerp(Ramp(Pigment,height),Ramp(Energy,height),ClampUnit(motion.Charge*(.85f+wave*.5f)));
        float rim=Highlight(surface.Rim-.046f,.025f)*.35f+Highlight(surface.Rim-.098f,.04f)*.21f;
        float glint=SmoothStep((surface.Radius-.54f)/.4f)*.29f;
        body=Vector3.Lerp(body,ShadeShell(point,surface,motion),.14f+.21f*wave);
        body=Vector3.Lerp(Rgb(0xDDE4EE),body,.88f+.12f*motion.Pigment);
        return Vector3.Lerp(body,Ice,ClampUnit(rim+glint));
    }

    // Interpolate signed distances rather than rescaling a cached image.
    private readonly record struct Fold(float Scale,float Radius,float Straight,float Blend,Motion Flow);
    private static int FoldPixel(Vector2 pixel,Fold shape)
    {
        Vector2 local=pixel/shape.Scale;
        Surface surface=MeasureSurface(local,shape.Flow);
        float dx=Max(0,Abs(pixel.X)-shape.Straight);
        float distance=shape.Radius-Sqrt(dx*dx+pixel.Y*pixel.Y);
        float weight=SmoothStep(shape.Blend*2.7f);
        float inside=surface.Rim*shape.Scale*(1-weight)+distance*weight;
        if(inside < -2)return 0;
        float opacity=SmoothStep(.5f+inside*.8f);
        if(opacity==0)return 0;
        float fade=SmoothStep(shape.Blend/.72f);
        var glass=Tint(local,surface,shape.Flow);
        float border=SmoothStep(1.5f-inside);
        var finish=Vector3.Lerp(new Vector3(246,247,250),new Vector3(219,222,241),border);
        var color=Vector3.Lerp(glass,finish,fade);
        var value=color*opacity+new Vector3(.5f);
        return ((int)(255*opacity+.5f)<<24)|((int)value.X<<16)|((int)value.Y<<8)|(int)value.Z;
    }

    internal readonly record struct FoldAppearance(float Phase,float Energy,float Pigment,string Mode)
    {
        internal int Side {get; init;}
    }

    /// <summary>Morph the radial surface continuously. O(width × side) time and scratch space.</summary>
    internal static void DrawFold(Graphics canvas,Rectangle bounds,float blend,FoldAppearance appearance)
    {
        int side=appearance.Side;
        var flow=ResolveMotion(appearance.Phase,appearance.Energy,appearance.Mode) with {Pigment=appearance.Pigment};
        var shape=new Fold(side*flow.Scale/2,bounds.Height*.5f,(bounds.Width-bounds.Height)*.5f,blend,flow);
        using var frame=RenderFold(bounds.Width,side,shape);
        DrawCompanion(frame,1-SmoothStep(blend/.36f),flow);
        canvas.DrawImageUnscaled(frame,bounds.Left,bounds.Top+(bounds.Height-side)/2);
    }

    private static Bitmap RenderFold(int width,int side,Fold shape)
    {
        var scratch=new Bitmap(width,side,PixelFormat.Format32bppPArgb);
        var block=scratch.LockBits(new Rectangle(0,0,width,side),ImageLockMode.WriteOnly,scratch.PixelFormat);
        try{FillSurface(block,shape);}
        finally{scratch.UnlockBits(block);}
        return scratch;
    }

    private static unsafe void FillSurface(BitmapData block,Fold shape)
    {
        float center=(block.Width-1)*.5f;
        for(int row=0;row<block.Height;row++){
            int* pixels=(int*)((byte*)block.Scan0+row*block.Stride);
            for(int column=0;column<block.Width;column++)
                pixels[column]=FoldPixel(new Vector2(column-center,row-(block.Height-1)*.5f),shape);
        }
    }
}
