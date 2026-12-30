using System.Drawing.Drawing2D;
using System.Reflection;

/// <summary>Native startup screen. O(visible pixels) paint time, fixed artwork memory.</summary>
internal sealed class StartupCover : Panel
{
    internal static readonly Color Navy = Color.FromArgb(8, 14, 29);
    private static readonly Color Accent = Color.FromArgb(126, 223, 255);
    private readonly Stream artwork = OpenResource("Orb.png");
    private readonly Image orb;
    private readonly Button retry = new()
    {
        Text = "重新连接", FlatStyle = FlatStyle.Flat, BackColor = Accent,
        ForeColor = Navy, Visible = false, Cursor = Cursors.Hand
    };
    private float ScaleFactor => Math.Min(DeviceDpi / 96f, Math.Min(Width / 310f, Height / 418f));
    private bool failed;

    /// <summary>Load the full icon group for window and tray.</summary>
    internal static Icon LoadIcon()
    {
        using var stream = OpenResource("EIKO.ico");
        return new Icon(stream, SystemInformation.SmallIconSize);
    }

    /// <summary>Open a packaged asset independent of the working directory.</summary>
    private static Stream OpenResource(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new FileNotFoundException(name);

    /// <summary>Initialize the cover without waiting for WebView2.</summary>
    internal StartupCover(Action reconnect)
    {
        DoubleBuffered = ResizeRedraw = true;
        Dock = DockStyle.Fill;
        BackColor = Navy;
        orb = Image.FromStream(artwork);
        retry.FlatAppearance.BorderSize = 0;
        retry.Click += (_, _) => reconnect();
        Controls.Add(retry);
        Report("正在准备本地通话…");
    }

    /// <summary>Expose actual progress or failure details to assistive software.</summary>
    internal void Report(string message, bool failure = false)
    {
        failed = failure;
        AccessibleName = Text = message;
        retry.Visible = failure;
        Invalidate();
    }

    /// <summary>Keep retry reachable in compact view and across DPI changes.</summary>
    protected override void OnResize(EventArgs arguments)
    {
        base.OnResize(arguments);
        float scale = ScaleFactor;
        retry.SetBounds(Width / 2 - (int)(68 * scale), Height / 2 + (int)(146 * scale),
            (int)(136 * scale), (int)(40 * scale));
    }

    /// <summary>Draw artwork and status in logical coordinates.</summary>
    protected override void OnPaint(PaintEventArgs arguments)
    {
        base.OnPaint(arguments);
        if (ScaleFactor <= 0) return;
        var canvas = arguments.Graphics;
        canvas.TranslateTransform(Width / 2f, Height / 2f);
        canvas.ScaleTransform(ScaleFactor, ScaleFactor);
        canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
        canvas.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        int diameter = failed ? 160 : Math.Clamp((int)(Height / ScaleFactor * .41f), 178, 322);
        int top = failed ? -195 : -(diameter + 106) / 2;
        canvas.DrawImage(orb, -diameter / 2, top, diameter, diameter);
        DrawCaption(canvas, "E I K O", top + diameter + 3, 32);
        if (failed) DrawCaption(canvas, "连接未完成", 19, 16);
        DrawMessage(canvas, failed ? 53 : top + diameter + 59);
    }

    /// <summary>Center the brand and optional failure heading.</summary>
    private void DrawCaption(Graphics canvas, string caption, int top, int pixels)
    {
        using var font = new Font("Segoe UI", pixels, FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center };
        canvas.DrawString(caption, font, Brushes.White, 0, top, format);
    }

    /// <summary>Wrap long errors within the available width.</summary>
    private void DrawMessage(Graphics canvas, int top)
    {
        float width = Math.Min(540, Width / ScaleFactor - 32);
        using var font = new Font("Microsoft YaHei UI", 15, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(failed ? Color.LightSteelBlue : Accent);
        using var format = new StringFormat { Alignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit };
        canvas.DrawString(Text, font, brush, new RectangleF(-width / 2, top, width, 84), format);
    }

    /// <summary>Release native image resources with the window.</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            orb.Dispose();
            artwork.Dispose();
        }
        base.Dispose(disposing);
    }
}
