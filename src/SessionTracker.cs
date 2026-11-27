using System.Diagnostics;
using System.Drawing.Imaging;

namespace CaptureView;

/// <summary>
/// Houdt voor de sessiekaart bij: hoe lang er beeld was, het scherpste frame (Laplace-variantie op
/// periodieke snapshots) en een miniatuur per moment. Draait op de capture-thread, maar doet alleen
/// elke paar seconden iets (een paar ms), dus het live beeld merkt er niets van.
/// </summary>
sealed class SessionTracker
{
    const double SnapshotSeconds = 5;
    readonly object _lock = new();
    long _lastSnapshot;
    Moment? _wantThumb;
    double _bestScore = -1;
    Bitmap? _best;
    DateTime _bestAt;
    DateTime? _firstFrame, _lastFrame;
    double _liveSeconds;
    long _lastFrameTicks;

    public GameSession Session { get; private set; }

    public SessionTracker(GameSession session) => Session = session;

    public TimeSpan LiveTime { get { lock (_lock) return TimeSpan.FromSeconds(_liveSeconds); } }
    public DateTime? FirstFrame { get { lock (_lock) return _firstFrame; } }
    public DateTime? LastFrame { get { lock (_lock) return _lastFrame; } }

    /// <summary>Kopie van het scherpste frame (of null).</summary>
    public (Bitmap? image, DateTime at) Best
    {
        get { lock (_lock) return (_best == null ? null : new Bitmap(_best), _bestAt); }
    }

    /// <summary>Nieuwe sessie (na lang geen signaal): alles opnieuw.</summary>
    public void Reset(GameSession session)
    {
        lock (_lock)
        {
            Session = session;
            _best?.Dispose(); _best = null; _bestScore = -1;
            _firstFrame = _lastFrame = null; _liveSeconds = 0; _lastFrameTicks = 0; _wantThumb = null;
        }
    }

    /// <summary>Volgend frame wordt de miniatuur van dit moment.</summary>
    public void RequestThumbnail(Moment m) { lock (_lock) _wantThumb = m; }

    public unsafe void OnFrame(IntPtr data, int pitch, int w, int h, PixelLayout layout)
    {
        long now = Stopwatch.GetTimestamp();
        Moment? thumbFor;
        bool snapshot;
        lock (_lock)
        {
            var wall = DateTime.Now;
            _firstFrame ??= wall;
            _lastFrame = wall;
            if (_lastFrameTicks != 0)
            {
                double gap = Stopwatch.GetElapsedTime(_lastFrameTicks, now).TotalSeconds;
                if (gap < 1) _liveSeconds += gap; // gaten (geen signaal) tellen niet mee
            }
            _lastFrameTicks = now;
            thumbFor = _wantThumb; _wantThumb = null;
            snapshot = _lastSnapshot == 0 || Stopwatch.GetElapsedTime(_lastSnapshot, now).TotalSeconds >= SnapshotSeconds;
            if (snapshot) _lastSnapshot = now;
        }
        if (thumbFor == null && !snapshot) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) { if (thumbFor != null) lock (_lock) _wantThumb ??= thumbFor; return; }

        // Alleen een snelle kopie hier (~3 MB); het rekenwerk gebeurt op de achtergrond.
        int size = pitch * (layout == PixelLayout.NV12 ? h * 3 / 2 : h);
        if (_copy.Length < size) _copy = new byte[size];
        System.Runtime.InteropServices.Marshal.Copy(data, _copy, 0, size);
        var copy = _copy;
        Task.Run(() =>
        {
            try
            {
                fixed (byte* p = copy)
                {
                    if (thumbFor != null) thumbFor.Thumbnail = ToBitmap((IntPtr)p, pitch, w, h, layout, 4);
                    if (snapshot) Snapshot((IntPtr)p, pitch, w, h, layout);
                }
            }
            catch (Exception ex) { Log.Write("snapshot: " + ex.Message); }
            finally { Volatile.Write(ref _busy, 0); }
        });
    }

    int _busy;
    byte[] _copy = [];

    unsafe void Snapshot(IntPtr data, int pitch, int w, int h, PixelLayout layout)
    {
        // Luma op halve resolutie, dan Laplace-variantie als maat voor scherpte.
        int step = layout == PixelLayout.YUY2 ? 2 : 1;
        int sw = w / 2, sh = h / 2;
        var luma = new byte[sw * sh];
        byte* p = (byte*)data;
        long sum = 0;
        for (int y = 0; y < sh; y++)
        {
            byte* row = p + (long)(y * 2) * pitch;
            for (int x = 0; x < sw; x++) { byte v = row[x * 2 * step]; luma[y * sw + x] = v; sum += v; }
        }
        double mean = (double)sum / luma.Length;
        if (mean < 30 || mean > 235) return; // zwart (laadscherm) of wit

        double s1 = 0, s2 = 0; int n = 0;
        for (int y = 1; y < sh - 1; y++)
            for (int x = 1; x < sw - 1; x++)
            {
                int i = y * sw + x;
                int lap = 4 * luma[i] - luma[i - 1] - luma[i + 1] - luma[i - sw] - luma[i + sw];
                s1 += lap; s2 += (double)lap * lap; n++;
            }
        double variance = s2 / n - (s1 / n) * (s1 / n);
        // Een beetje voorkeur voor goed belichte beelden boven donkere met veel ruis.
        double score = variance * Math.Min(1, mean / 80);
        lock (_lock) { if (score <= _bestScore) return; }

        var bmp = ToBitmap(data, pitch, w, h, layout, 2);
        lock (_lock)
        {
            if (score <= _bestScore) { bmp.Dispose(); return; }
            _best?.Dispose();
            _best = bmp; _bestScore = score; _bestAt = DateTime.Now;
        }
    }

    /// <summary>YUV (BT.709, studio-bereik) naar RGB, verkleind met factor <paramref name="div"/>.</summary>
    static unsafe Bitmap ToBitmap(IntPtr data, int pitch, int w, int h, PixelLayout layout, int div)
    {
        int bw = w / div, bh = h / div;
        var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppRgb);
        var bd = bmp.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            byte* src = (byte*)data;
            for (int y = 0; y < bh; y++)
            {
                int sy = y * div;
                uint* dst = (uint*)((byte*)bd.Scan0 + (long)y * bd.Stride);
                for (int x = 0; x < bw; x++)
                {
                    int sx = x * div;
                    int Y, U, V;
                    if (layout == PixelLayout.NV12)
                    {
                        Y = src[(long)sy * pitch + sx];
                        byte* uv = src + (long)pitch * h + (long)(sy / 2) * pitch + (sx & ~1);
                        U = uv[0]; V = uv[1];
                    }
                    else
                    {
                        byte* px = src + (long)sy * pitch + (sx & ~1) * 2;
                        Y = px[(sx & 1) == 0 ? 0 : 2]; U = px[1]; V = px[3];
                    }
                    double c = 1.164 * (Y - 16), d = U - 128, e = V - 128;
                    int r = (int)(c + 1.793 * e), g = (int)(c - 0.213 * d - 0.533 * e), b = (int)(c + 2.112 * d);
                    dst[x] = (uint)(Math.Clamp(r, 0, 255) << 16 | Math.Clamp(g, 0, 255) << 8 | Math.Clamp(b, 0, 255));
                }
            }
        }
        finally { bmp.UnlockBits(bd); }
        return bmp;
    }
}
