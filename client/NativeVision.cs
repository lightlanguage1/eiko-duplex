using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

/// <summary>UI-thread-only opt-in image sources. O(pixels) time and storage per capture.</summary>
internal sealed class NativeVision : IDisposable
{
    private const int MaxEdge = 640;
    private bool screenEnabled;
    private bool disposed;
    private CameraGraph? camera;

    /// <summary>Open the first registered camera and start buffering video only.</summary>
    public void StartCamera()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Stop();
        var pending = new CameraGraph();
        try
        {
            pending.Start();
            camera = pending;
        }
        finally
        {
            if (camera != pending) pending.Dispose();
        }
    }

    /// <summary>Enable on-demand capture of the primary display.</summary>
    public void StartScreen()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Stop();
        screenEnabled = true;
    }

    /// <summary>Disable capture and release the camera immediately.</summary>
    public void Stop()
    {
        screenEnabled = false;
        var previous = camera;
        camera = null;
        previous?.Dispose();
    }

    /// <summary>Return raw base64 JPEG, or an empty string when no frame is available.</summary>
    public string Capture() => screenEnabled ? CaptureScreen() : camera?.Capture() ?? "";

    /// <summary>Read the primary display without saving an intermediate file.</summary>
    private static string CaptureScreen()
    {
        if (Screen.PrimaryScreen is not { } display) return "";
        var bounds = display.Bounds;
        using var frame = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(frame))
            graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        return EncodeFrame(frame);
    }

    /// <summary>Fit inside a square without upscaling or changing the aspect ratio.</summary>
    private static string EncodeFrame(Bitmap frame)
    {
        double scale = Math.Min(1d, (double)MaxEdge / Math.Max(frame.Width, frame.Height));
        int width = Math.Max(1, (int)Math.Round(frame.Width * scale));
        int height = Math.Max(1, (int)Math.Round(frame.Height * scale));
        using var resized = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(resized))
        {
            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            graphics.DrawImage(frame, new Rectangle(0, 0, width, height));
        }
        using var stream = new MemoryStream();
        resized.Save(stream, ImageFormat.Jpeg);
        return Convert.ToBase64String(stream.GetBuffer(), 0, checked((int)stream.Length));
    }

    /// <summary>Permanently disable this source.</summary>
    public void Dispose()
    {
        disposed = true;
        Stop();
    }

    /// <summary>DirectShow graph with a buffered RGB24 sample grabber and a null renderer.</summary>
    private sealed class CameraGraph : IDisposable
    {
        private static readonly Guid Video = new("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid Rgb24 = new("E436EB7D-524F-11CE-9F53-0020AF0BA770");
        private static readonly Guid VideoInfo = new("05589F80-C356-11CE-BF01-00AA0055595A");
        private const int WrongState = unchecked((int)0x80040227);
        private readonly Stack<object> owned = new();
        private IMediaControl? control;
        private ISampleGrabber? grabber;
        private Size dimensions;

        /// <summary>Connect only the video capture pin, without any audio or preview window.</summary>
        public void Start()
        {
            var graph = (IGraphBuilder)CreateComponent("E436EBB3-524F-11CE-9F53-0020AF0BA770");
            var builder = (ICaptureGraphBuilder2)CreateComponent("BF87B6E1-8C27-11D0-B3F0-00AA003761C5");
            builder.SetFiltergraph(graph);
            var source = OpenCamera();
            var sampler = (IBaseFilter)CreateComponent("C1F400A0-3F08-11D3-9F0B-006008039E37");
            var renderer = (IBaseFilter)CreateComponent("C1F400A4-3F08-11D3-9F0B-006008039E37");
            graph.AddFilter(source, "Video input");
            graph.AddFilter(sampler, "RGB sampler");
            graph.AddFilter(renderer, "Null renderer");
            grabber = (ISampleGrabber)sampler;
            var request = new MediaType { Major = Video, Subtype = Rgb24, FormatType = VideoInfo };
            grabber.SetMediaType(ref request);
            grabber.SetBufferSamples(true);
            Guid capturePin = new("FB6C4281-0353-11D1-905F-0000C0CC16BA");
            var videoType = Video;
            builder.RenderStream(ref capturePin, ref videoType, source, sampler, renderer);
            dimensions = ReadDimensions(grabber);
            control = (IMediaControl)graph;
            control.Run();
        }

        /// <summary>Track one COM reference per activation for reverse-order release.</summary>
        private object CreateComponent(string classId)
        {
            var component = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(classId), true)!)!;
            owned.Push(component);
            return component;
        }

        /// <summary>Bind the first video input moniker.</summary>
        private IBaseFilter OpenCamera()
        {
            var devices = (ICreateDevEnum)CreateComponent("62BE5D10-60EB-11D0-BD3B-00A0C911CE86");
            Guid category = new("860BB310-5D01-11D0-BD3B-00A0C911CE86");
            devices.CreateClassEnumerator(ref category, out var entries, 0);
            if (entries is null) throw new InvalidOperationException("未找到摄像头");
            owned.Push(entries);
            var monikers = new IMoniker[1];
            int status = entries.Next(1, monikers, IntPtr.Zero);
            Marshal.ThrowExceptionForHR(status);
            if (status != 0) throw new InvalidOperationException("未找到摄像头");
            owned.Push(monikers[0]);
            var filterId = typeof(IBaseFilter).GUID;
            monikers[0].BindToObject(null!, null!, ref filterId, out var source);
            owned.Push(source);
            return (IBaseFilter)source;
        }

        /// <summary>Validate VIDEOINFOHEADER before reading its BITMAPINFOHEADER.</summary>
        private static Size ReadDimensions(ISampleGrabber sampler)
        {
            const int HeaderBytes = 88, WidthOffset = 52, HeightOffset = 56;
            sampler.GetConnectedMediaType(out var format);
            try
            {
                if (format.FormatType != VideoInfo || format.Subtype != Rgb24 ||
                    format.Length < HeaderBytes || format.Block == IntPtr.Zero)
                    throw new NotSupportedException("摄像头不支持 RGB24 视频格式");
                int width = Marshal.ReadInt32(format.Block, WidthOffset);
                int height = Marshal.ReadInt32(format.Block, HeightOffset);
                if (width <= 0 || height <= 0) throw new NotSupportedException("摄像头视频尺寸无效");
                return new Size(width, height);
            }
            finally
            {
                Marshal.FreeCoTaskMem(format.Block);
                if (format.Unknown != IntPtr.Zero) Marshal.Release(format.Unknown);
            }
        }

        /// <summary>Read the current bottom-up DIB after the first sample arrives.</summary>
        public string Capture()
        {
            if (grabber is null) return "";
            int length = 0;
            int status = grabber.GetCurrentBuffer(ref length, IntPtr.Zero);
            if (status == WrongState) return "";
            Marshal.ThrowExceptionForHR(status);
            if (length == 0) return "";
            using var frame = new Bitmap(dimensions.Width, dimensions.Height, PixelFormat.Format24bppRgb);
            var pixels = frame.LockBits(new Rectangle(Point.Empty, dimensions),
                ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int capacity = checked(pixels.Stride * dimensions.Height);
                if (length != capacity) throw new InvalidDataException("摄像头帧大小与视频格式不一致");
                Marshal.ThrowExceptionForHR(grabber.GetCurrentBuffer(ref length, pixels.Scan0));
                if (length != capacity) return "";
            }
            finally { frame.UnlockBits(pixels); }
            frame.RotateFlip(RotateFlipType.RotateNoneFlipY);
            return EncodeFrame(frame);
        }

        /// <summary>Release partially built graphs as well as running ones.</summary>
        public void Dispose()
        {
            grabber = null;
            try { control?.Stop(); }
            finally
            {
                control = null;
                while (owned.TryPop(out var component)) Marshal.ReleaseComObject(component);
            }
        }
    }

    // Native AM_MEDIA_TYPE. The two Win32 BOOL members occupy four bytes each.
    [StructLayout(LayoutKind.Sequential)]
    private struct MediaType
    {
        public Guid Major, Subtype;
        public int FixedSize, TemporalCompression, SampleSize;
        public Guid FormatType;
        public IntPtr Unknown;
        public int Length;
        public IntPtr Block;
    }

    // Uncalled methods reserve native vtable slots. Only invoked signatures are projected.
    [ComImport, Guid("29840822-5B84-11D0-BD3B-00A0C911CE86"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        void CreateClassEnumerator(ref Guid category, out IEnumMoniker? entries, int flags);
    }

    [ComImport, Guid("56A86895-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBaseFilter { }

    [ComImport, Guid("56A868A9-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphBuilder
    {
        void AddFilter(IBaseFilter filter, [MarshalAs(UnmanagedType.LPWStr)] string name);
    }

    [ComImport, Guid("93E5A4E0-2D50-11D2-ABFA-00A0C9C6E38D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICaptureGraphBuilder2
    {
        void SetFiltergraph(IGraphBuilder graph);
        void GetFiltergraph();
        void SetOutputFileName();
        void FindInterface();
        void RenderStream(ref Guid category, ref Guid type, [MarshalAs(UnmanagedType.IUnknown)] object source,
            IBaseFilter intermediate, IBaseFilter sink);
    }

    [ComImport, Guid("6B652FFF-11FE-4FCE-92AD-0266B5D7C78F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISampleGrabber
    {
        void SetOneShot();
        void SetMediaType(ref MediaType format);
        void GetConnectedMediaType(out MediaType format);
        void SetBufferSamples([MarshalAs(UnmanagedType.Bool)] bool enabled);
        [PreserveSig] int GetCurrentBuffer(ref int length, IntPtr destination);
    }

    [ComImport, Guid("56A868B1-0AD4-11CE-B03A-0020AF0BA770"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IMediaControl
    {
        void Run();
        void Pause();
        void Stop();
    }
}
