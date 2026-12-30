using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using static System.MathF;

/// <summary>Polar glass surface rendered to premultiplied alpha. O(side²) time and space.</summary>
internal static partial class GlassOrb
{
    private const int AssetSide = 512;
    private static readonly int[] IconSizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
    private static readonly Vector3 Ice = new(239, 255, 255);
    private static readonly Vector3 Sky = new(110, 199, 255);
    private static readonly Vector3 Blue = new(49, 119, 237);
    private static readonly Vector3 Pearl = new(196, 198, 255);
    private readonly record struct Motion(float Scale, float Drift, float Tilt, float Charge, float Pigment=1);
    private readonly record struct Surface(float Radius, float Rim, float Core, float Lobe);

    /// <summary>Composite a centered transparent frame without changing graphics state.</summary>
    internal static void Draw(Graphics canvas, RectangleF box, float phase, float energy, string mode,float pigment=1)
    {
        int side = (int)Round(Min(box.Width, box.Height));
        if (side < 1) return;
        var motion=ResolveMotion(phase, energy, mode);
        using var frame=RenderFrame(side,motion with { Pigment=pigment });
        canvas.DrawImageUnscaled(frame, (int)Round(box.X + (box.Width - side) / 2),
            (int)Round(box.Y + (box.Height - side) / 2));
    }

    private static Motion ResolveMotion(float phase, float energy, string mode)
    {
        float level = float.IsFinite(energy) ? ClampUnit(energy) : 0;
        float swing = Sin(phase*2.3f);
        float charge = mode switch
        {
            "speaking" => .28f + .72f * level,
            "listening" => .04f + .96f * level,
            "thinking" or "working" => .6f + .34f * Cos(phase * 4),
            _ => .05f
        };
        float drift = mode is "thinking" or "working" ? phase*2.4f : phase;
        return new(.965f + .019f * swing + .028f * charge, drift,
            phase*.32f + .08f * swing + .14f * charge * Sin(2 * phase), charge);
    }

    private static float ClampUnit(float value) => Math.Clamp(value, 0f, 1f);

    private static float SmoothStep(float value)
    {
        float weight = ClampUnit(value);
        return weight * weight * (3 - 2 * weight);
    }

    private static float Highlight(float offset, float width)
    {
        float distance = offset / width;
        return 1 / (1 + distance * distance);
    }

    /// <summary>Rounded glass pebble with a stable silhouette during speech.</summary>
    private static Surface MeasureSurface(Vector2 point, Motion motion)
    {
        float horizontal=Abs(point.X);
        float vertical=Abs(point.Y)*1.09f;
        float radius=Cbrt(horizontal*horizontal*horizontal+vertical*vertical*vertical);
        float edge=.932f+.008f*Sin(motion.Drift+point.X*3);
        return new(radius,edge-radius,radius,1-radius);
    }

    private static Vector3 ShadeShell(Vector2 point, Surface surface, Motion motion)
    {
        float light = -.56f * point.X - .78f * point.Y;
        float band = surface.Core + .045f * light;
        float sheen = Cos(4 * point.X - 2 * point.Y + motion.Drift);
        Vector3 tint = Vector3.Lerp(Sky, Pearl, ClampUnit(.18f + .58f * point.X - .18f * sheen));
        Vector3 body = Vector3.Lerp(Blue, tint, SmoothStep((band + .02f) / .19f));
        float diffuse = .35f + .42f * light + .16f * sheen + .13f * surface.Lobe;
        body = Vector3.Lerp(body, Ice, ClampUnit(diffuse) * SmoothStep(surface.Core / .17f));
        float bend = surface.Rim - .085f - .056f * light;
        body = Vector3.Lerp(body, Blue, (.29f - .22f * light) * Highlight(bend, .06f));
        float glint = Highlight(surface.Rim - .024f, .014f) * (.72f + .26f * sheen);
        float arc = surface.Radius + .155f * light + .042f * sheen;
        float gleam = Highlight(arc - .691f, .013f) * (.24f + .19f * sheen);
        glint += gleam * SmoothStep(surface.Rim / .06f);
        float caustic = Highlight(band - .118f - .052f * sheen, .028f);
        return Vector3.Lerp(body, Ice, ClampUnit(glint + caustic * (.36f + .2f * motion.Charge)));
    }

    private static int SamplePixel(Vector2 point, Motion motion, float footprint)
    {
        Surface surface = MeasureSurface(point, motion);
        if (surface.Rim < -.15f) return 0;
        float coverage = SmoothStep(.5f + surface.Rim / footprint);
        float halo = .24f * SmoothStep(1 + surface.Rim / .12f);
        float opacity = halo + coverage * (.954f - halo);
        Vector3 tone = Vector3.Lerp(Sky,Tint(point, surface, motion), coverage);
        Vector3 color = tone * opacity + new Vector3(.5f);
        return ((int)(255 * opacity + .5f) << 24) | ((int)color.X << 16) | ((int)color.Y << 8) | (int)color.Z;
    }

    private static Bitmap RenderFrame(int side, Motion motion)
    {
        float pitch = 2 / (side * motion.Scale);
        float center = (side - 1) * .5f;
        var pixels = new int[side * side];
        for (int row = 0; row < side; row++)
        {
            for (int column = 0; column < side; column++)
            {
                Vector2 point = new(column - center, row - center);
                pixels[row * side + column] = SamplePixel(point * pitch, motion, 1.35f * pitch);
            }
        }
        var frame = new Bitmap(side, side, PixelFormat.Format32bppPArgb);
        var region = frame.LockBits(new Rectangle(0, 0, side, side), ImageLockMode.WriteOnly, frame.PixelFormat);
        try { Marshal.Copy(pixels, 0, region.Scan0, pixels.Length); }
        finally { frame.UnlockBits(region); }
        DrawCompanion(frame,1,motion);
        return frame;
    }

    /// <summary>Export a transparent desktop artwork and PNG-backed Windows icon family.</summary>
    internal static void WriteAssets(string directory)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "Orb.png"), EncodeFrame(AssetSide));
        byte[][] frames = IconSizes.Select(EncodeFrame).ToArray();
        using var stream = File.Create(Path.Combine(directory, "EIKO.ico"));
        using var writer = new BinaryWriter(stream);
        WriteDirectory(writer, frames);
        foreach (byte[] frame in frames) writer.Write(frame);
    }

    private static byte[] EncodeFrame(int side)
    {
        using var frame = RenderFrame(side, ResolveMotion(0, 0, "idle"));
        using var stream = new MemoryStream();
        frame.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static void WriteDirectory(BinaryWriter writer, byte[][] frames)
    {
        const int HeaderSize = 6, EntrySize = 16;
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)frames.Length);
        int offset = HeaderSize + EntrySize * frames.Length;
        for (int i = 0; i < frames.Length; i++)
        {
            byte dimension = (byte)(IconSizes[i] % 256);
            writer.Write(dimension);
            writer.Write(dimension);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(frames[i].Length);
            writer.Write(offset);
            offset += frames[i].Length;
        }
    }
}
