using System;
using System.Runtime.InteropServices;

/// <summary>UI-thread DirectComposition presenter. Each frame costs O(width * height) time and GPU storage.</summary>
internal static unsafe class NativeComposition
{
    private const int Hardware = 1, BgraSupport = 0x20, SdkVersion = 7;
    private const int Bgra8Unorm = 87, Premultiplied = 1, CopyBlend = 1, PixelUnits = 1;
    private const int BytesPerPixel = 4, MaxDimension = 16384;
    private const int Commit = 3, CreateVisual = 6, CreateSurface = 8, CreateTargetForHwnd = 24;
    private const int SetRoot = 3, SetContent = 15, BeginDraw = 3, EndDraw = 4;
    private const int CreateBitmap = 4, CopyFromMemory = 10, DrawBitmap = 26;
    private const int SetPrimitiveBlend = 78, SetUnitMode = 80;
    private static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid DesktopDevice = new("5f4633fe-1e08-4cb8-8c75-ce24333f5602");
    private static readonly Guid DrawingContext = new("e8f7fe7a-191c-466d-ad95-975678bda998");

    private struct Presenter
    {
        public nint Device, Target, Visual, Surface, Bitmap;
        public int Width, Height;
    }

    private readonly record struct PixelSize(int Width, int Height);
    private readonly record struct PixelOffset(int Horizontal, int Vertical);
    private readonly record struct Bounds(float Left, float Top, float Right, float Bottom);
    private readonly record struct BitmapFormat(int Format, int Alpha, float HorizontalDpi, float VerticalDpi);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driver, nint software, int flags,
        nint levels, int count, int version, out nint device, nint level, nint immediateContext);
    [DllImport("d2d1.dll")]
    private static extern int D2D1CreateDevice(nint dxgiDevice, nint properties, out nint device);
    [DllImport("dcomp.dll")]
    private static extern int DCompositionCreateDevice2(nint renderer, in Guid requested, out nint device);

    // Slots include inherited methods, per Windows SDK dcomp.h, d2d1.h and d2d1_1.h.
    private static nint Method(nint instance, int slot) => (*(nint**)instance)[slot];
    private static int Invoke(nint instance, int slot) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)Method(instance, slot))(instance);
    private static int Assign(nint instance, int slot, nint value) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Method(instance, slot))(instance, value);
    private static void Release(ref nint instance)
    {
        if (instance != 0) Marshal.Release(instance);
        instance = 0;
    }

    /// <summary>Build the D3D11 to DXGI to Direct2D device chain, retaining only the composition device.</summary>
    private static bool CreateDevice(Presenter* state)
    {
        nint direct3D = 0, dxgi = 0, direct2D = 0;
        try
        {
            return D3D11CreateDevice(0, Hardware, 0, BgraSupport, 0, 0, SdkVersion, out direct3D, 0, 0) >= 0
                && Marshal.QueryInterface(direct3D, in DxgiDevice, out dxgi) >= 0
                && D2D1CreateDevice(dxgi, 0, out direct2D) >= 0
                && DCompositionCreateDevice2(direct2D, in DesktopDevice, out state->Device) >= 0;
        }
        finally
        {
            Release(ref direct2D);
            Release(ref dxgi);
            Release(ref direct3D);
        }
    }

    /// <summary>Compose above native child windows without changing their input routing.</summary>
    private static bool AttachWindow(Presenter* state, nint window)
    {
        const int Topmost = 1;
        var device = state->Device;
        var createTarget = (delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Method(device, CreateTargetForHwnd);
        var createVisual = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(device, CreateVisual);
        return createTarget(device, window, Topmost, &state->Target) >= 0
            && createVisual(device, &state->Visual) >= 0
            && Assign(state->Target, SetRoot, state->Visual) >= 0;
    }

    /// <summary>Return an opaque presenter or zero when hardware composition is unavailable.</summary>
    internal static nint eiko_create(nint hwnd)
    {
        if (hwnd == 0) return 0;
        var state = (Presenter*)NativeMemory.AllocZeroed((nuint)sizeof(Presenter));
        try
        {
            if (CreateDevice(state) && AttachWindow(state, hwnd)) return (nint)state;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            System.Diagnostics.Trace.WriteLine(error);
        }
        eiko_destroy((nint)state);
        return 0;
    }

    /// <summary>Allocate the replacement first so allocation failure preserves the last committed frame.</summary>
    private static bool EnsureSurface(Presenter* state, int width, int height)
    {
        if (state->Width == width && state->Height == height) return true;
        var create = (delegate* unmanaged[Stdcall]<nint, int, int, int, int, nint*, int>)Method(state->Device, CreateSurface);
        nint surface = 0;
        if (create(state->Device, width, height, Bgra8Unorm, Premultiplied, &surface) < 0) return false;
        if (Assign(state->Visual, SetContent, surface) < 0)
        {
            Release(ref surface);
            return false;
        }
        Release(ref state->Bitmap);
        Release(ref state->Surface);
        state->Surface = surface;
        state->Width = width;
        state->Height = height;
        return true;
    }

    /// <summary>Reuse the Direct2D source bitmap until the physical pixel size changes.</summary>
    private static bool UploadFrame(Presenter* state, nint drawing, nint pixels, int stride)
    {
        if (state->Bitmap != 0)
        {
            var upload = (delegate* unmanaged[Stdcall]<nint, nint, nint, int, int>)Method(state->Bitmap, CopyFromMemory);
            return upload(state->Bitmap, 0, pixels, stride) >= 0;
        }
        const float DefaultDpi = 96;
        var format = new BitmapFormat(Bgra8Unorm, Premultiplied, DefaultDpi, DefaultDpi);
        var size = new PixelSize(state->Width, state->Height);
        var create = (delegate* unmanaged[Stdcall]<nint, PixelSize, nint, int, BitmapFormat*, nint*, int>)Method(drawing, CreateBitmap);
        return create(drawing, size, pixels, stride, &format, &state->Bitmap) >= 0;
    }

    /// <summary>Replace all pixels, including transparent ones, at the compositor's atlas offset.</summary>
    private static void DrawFrame(Presenter* state, nint drawing, PixelOffset offset)
    {
        const int NearestNeighbor = 0;
        var bounds = new Bounds(offset.Horizontal, offset.Vertical,
            offset.Horizontal + state->Width, offset.Vertical + state->Height);
        ((delegate* unmanaged[Stdcall]<nint, int, void>)Method(drawing, SetUnitMode))(drawing, PixelUnits);
        ((delegate* unmanaged[Stdcall]<nint, int, void>)Method(drawing, SetPrimitiveBlend))(drawing, CopyBlend);
        var draw = (delegate* unmanaged[Stdcall]<nint, nint, Bounds*, float, int, nint, void>)Method(drawing, DrawBitmap);
        draw(drawing, state->Bitmap, &bounds, 1f, NearestNeighbor, 0);
    }

    /// <summary>DirectComposition owns the Direct2D BeginDraw and EndDraw pair.</summary>
    private static bool UpdateSurface(Presenter* state, nint pixels, int stride)
    {
        var begin = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, PixelOffset*, int>)Method(state->Surface, BeginDraw);
        var requested = DrawingContext;
        nint drawing = 0;
        PixelOffset offset;
        if (begin(state->Surface, 0, &requested, &drawing, &offset) < 0) return false;
        int result;
        try
        {
            if (!UploadFrame(state, drawing, pixels, stride)) return false;
            DrawFrame(state, drawing, offset);
        }
        finally
        {
            Release(ref drawing);
            result = Invoke(state->Surface, EndDraw);
        }
        return result >= 0;
    }

    /// <summary>Submit top-down premultiplied BGRA pixels synchronously. Recreate on device loss.</summary>
    internal static int eiko_present(nint ctx, nint pixels, int width, int height, int stride)
    {
        if (ctx == 0 || pixels == 0 || width is <= 0 or > MaxDimension || height is <= 0 or > MaxDimension
            || stride < width * BytesPerPixel || stride > int.MaxValue / height) return 0;
        var state = (Presenter*)ctx;
        return EnsureSurface(state, width, height) && UpdateSurface(state, pixels, stride)
            && Invoke(state->Device, Commit) >= 0 ? 1 : 0;
    }

    /// <summary>Release once on the creating thread before destroying the associated window.</summary>
    internal static void eiko_destroy(nint device)
    {
        if (device == 0) return;
        var state = (Presenter*)device;
        Release(ref state->Bitmap);
        Release(ref state->Surface);
        Release(ref state->Visual);
        Release(ref state->Target);
        Release(ref state->Device);
        NativeMemory.Free(state);
    }
}
