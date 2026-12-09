using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace CaptureView;

/// <summary>
/// Ontwerptaal: rustig en compact (in de geest van Linear/Raycast), warme aardse donkertinten,
/// één accentkleur: signaal-oranje. Koppen in Inria Serif, de rest in Bahnschrift.
/// </summary>
static class Theme
{
    public static readonly Color Background = Color.FromArgb(0x1A, 0x18, 0x15);
    public static readonly Color Surface = Color.FromArgb(0x23, 0x20, 0x1C);
    public static readonly Color SurfaceHover = Color.FromArgb(0x2D, 0x29, 0x24);
    public static readonly Color Border = Color.FromArgb(0x37, 0x32, 0x2C);
    public static readonly Color Text = Color.FromArgb(0xEE, 0xE7, 0xDD);
    public static readonly Color TextMuted = Color.FromArgb(0x9E, 0x94, 0x87);
    public static readonly Color TextFaint = Color.FromArgb(0x6E, 0x66, 0x5C);
    public static readonly Color Accent = Color.FromArgb(0xE8, 0x74, 0x3B);
    public static readonly Color AccentSoft = Color.FromArgb(0x3A, 0x26, 0x1B);
    public static readonly Color Ok = Accent;
    public static readonly Color Warn = Color.FromArgb(0xD9, 0xA4, 0x41);

    static readonly PrivateFontCollection _fonts = new();
    static FontFamily? _serif;
    static FontFamily? _sans;
    static FontFamily? _icons;

    public static FontFamily Serif => _serif ??= LoadSerif();
    public static FontFamily Sans => _sans ??= Pick("Bahnschrift", "Segoe UI Variable Text", "Segoe UI");
    public static FontFamily Icons => _icons ??= Pick("Segoe Fluent Icons", "Segoe MDL2 Assets");

    public static Font SerifFont(float size, FontStyle style = FontStyle.Regular) => new(Serif, size, style, GraphicsUnit.Pixel);
    public static Font SansFont(float size, FontStyle style = FontStyle.Regular) => new(Sans, size, style, GraphicsUnit.Pixel);
    public static Font IconFont(float size) => new(Icons, size, FontStyle.Regular, GraphicsUnit.Pixel);

    // Segoe Fluent Icons glyphs
    public const string IconVolume = "";
    public const string IconMute = "";
    public const string IconSettings = "";
    public const string IconFullscreen = "";
    public const string IconCheck = "";
    public const string IconClose = "";
    public const string IconVideo = "";
    public const string IconPlay = "";
    public const string IconChevronDown = "\uE70D";
    public const string IconFolder = "";

    static FontFamily Pick(params string[] names)
    {
        using var installed = new InstalledFontCollection();
        foreach (var n in names)
        {
            var f = installed.Families.FirstOrDefault(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            if (f != null) return f;
        }
        return FontFamily.GenericSansSerif;
    }

    static FontFamily LoadSerif()
    {
        // Ingebouwd lettertype (src/Fonts/*.ttf), anders geïnstalleerd, anders een rustige terugval.
        var asm = typeof(Theme).Assembly;
        foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith("Fonts.") && n.EndsWith(".ttf")))
        {
            using var s = asm.GetManifestResourceStream(res)!;
            var data = new byte[s.Length];
            s.ReadExactly(data);
            var ptr = Marshal.AllocCoTaskMem(data.Length);
            Marshal.Copy(data, 0, ptr, data.Length);
            _fonts.AddMemoryFont(ptr, data.Length); // geheugen blijft bewust staan zolang het programma draait
        }
        var embedded = _fonts.Families.FirstOrDefault(f => f.Name.StartsWith("Inria Serif", StringComparison.OrdinalIgnoreCase));
        var family = embedded ?? Pick("Inria Serif", "Georgia", "Cambria");
        Log.Write($"Kopletter: {family.Name}{(embedded != null ? " (ingebouwd)" : "")}");
        return family;
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void Prepare(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    // Windows 11: afgeronde hoeken en donkere modus voor randloze vensters
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void ApplyWindowChrome(IntPtr hwnd, bool rounded)
    {
        int dark = 1;
        DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        int corner = rounded ? 3 : 1; // DWMWCP_ROUNDSMALL : DONOTROUND
        DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int)); // DWMWA_WINDOW_CORNER_PREFERENCE
        int border = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int)); // DWMWA_BORDER_COLOR
    }
}
