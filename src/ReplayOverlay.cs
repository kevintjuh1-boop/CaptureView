using System.Drawing.Imaging;
using System.Drawing.Text;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DBitmap = Vortice.Direct2D1.ID2D1Bitmap1;
using GdiPixelFormat = System.Drawing.Imaging.PixelFormat;
using Color = System.Drawing.Color;

namespace CaptureView;

/// <summary>
/// Wat er over het beeld heen ligt rond een herhaling: zwarte filmbalken die in- en uitschuiven met
/// "Nog een keer." erin, een dun voortgangslijntje, daarna een crossfade terug naar live en kort een
/// LIVE-label. Getekend met Direct2D direct op de backbuffer (zelfde GPU-device); alleen actief zolang er
/// iets te zien is, dus zonder enige invloed op het live beeld daarbuiten.
/// </summary>
public sealed class ReplayOverlay : IDisposable
{
    const double BarsIn = 0.55, BarsOut = 0.42, CaptionDelay = 0.22, CaptionIn = 0.5;
    const double LiveIn = 0.35, LiveHold = 1.7, LiveOut = 0.45;

    readonly double _start;
    double _barsOutStart = -1, _fadeStart = -1, _fadeDuration = 0.5, _liveStart = -1;
    public double Progress { get; set; }
    public string SpeedLabel { get; set; } = "0,5×"; // rechts in de onderste balk; mag tijdens het afspelen veranderen
    string? _builtSpeed;
    public string Caption { get; init; } = "Nog een keer.";

    // Device-resources (lazy, op de render-thread onder de renderer-lock)
    ID2D1SolidColorBrush? _brush;
    D2DBitmap? _caption, _speed, _live;
    float _capW, _capH, _spdW, _spdH, _liveW, _liveH;
    int _builtForHeight;

    public ReplayOverlay(double now) => _start = now;

    public bool InReplay => _fadeStart < 0;

    public void BeginBarsOut(double now) { if (_barsOutStart < 0) _barsOutStart = now; }

    /// <summary>Terug naar live: crossfade vanaf de bevroren laatste herhaal-frame, dan het LIVE-label.</summary>
    public void BeginFade(double now, double duration)
    {
        _fadeStart = now;
        _fadeDuration = duration;
        _liveStart = now + duration * 0.4;
    }

    static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
    static double EaseOut(double t) => 1 - Math.Pow(1 - Clamp01(t), 3);
    static double EaseIn(double t) => Math.Pow(Clamp01(t), 3);
    static double EaseInOut(double t) { t = Clamp01(t); return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2; }

    /// <summary>Tekent de overlay. Geeft false terug als hij helemaal klaar is.</summary>
    public bool Draw(ID2D1DeviceContext dc, D2DBitmap? freeze, int w, int h, double now)
    {
        EnsureResources(dc, h);
        float s = h / 1080f;
        var brush = _brush!;

        if (_fadeStart < 0)
        {
            // ---- herhaling: balken + onderschrift ----
            double barT = EaseOut((now - _start) / BarsIn);
            if (_barsOutStart >= 0) barT *= 1 - EaseIn((now - _barsOutStart) / BarsOut);
            float barH = (float)Math.Max(h * 0.085, (h - w / 2.39) / 2);
            float vis = (float)(barH * barT);
            if (vis > 0.5f)
            {
                brush.Color = new Color4(0.012f, 0.010f, 0.008f, 1f);
                brush.Opacity = 1f;
                dc.FillRectangle(new Vortice.RawRectF(0, 0, w, vis), brush);
                dc.FillRectangle(new Vortice.RawRectF(0, h - vis, w, h), brush);

                // voortgang: haarlijn op de bovenrand van de onderste balk
                float lineH = Math.Max(1.5f, 2.2f * s);
                float ly = h - vis;
                brush.Color = new Color4(0.93f, 0.91f, 0.87f, 1f);
                brush.Opacity = (float)(0.10 * barT);
                dc.FillRectangle(new Vortice.RawRectF(0, ly, w, ly + lineH), brush);
                brush.Color = Accent;
                brush.Opacity = (float)(0.9 * barT);
                dc.FillRectangle(new Vortice.RawRectF(0, ly, (float)(w * Clamp01(Progress)), ly + lineH), brush);
            }

            double capT = EaseOut((now - _start - CaptionDelay) / CaptionIn);
            if (_barsOutStart >= 0) capT *= 1 - EaseOut((now - _barsOutStart) / (BarsOut * 0.6));
            if (capT > 0.003 && _caption != null && _speed != null)
            {
                float cy = h - vis / 2;
                float rise = (float)((1 - capT) * 10 * s);
                float x = w * 0.055f;
                DrawBitmap(dc, _caption, x, cy - _capH / 2 + rise, _capW, _capH, (float)capT);
                DrawBitmap(dc, _speed, w - x - _spdW, cy - _spdH / 2 + rise, _spdW, _spdH, (float)(capT * 0.9));
            }
            return true;
        }

        // ---- terug naar live ----
        double fadeT = (now - _fadeStart) / _fadeDuration;
        if (freeze != null && fadeT < 1)
        {
            float op = (float)(1 - EaseInOut(fadeT));
            var src = freeze.PixelSize;
            dc.DrawBitmap(freeze, new Vortice.RawRectF(0, 0, w, h), op, Vortice.Direct2D1.InterpolationMode.Linear,
                new Vortice.RawRectF(0, 0, src.Width, src.Height), null);
        }

        double lt = now - _liveStart;
        if (lt > 0 && _live != null)
        {
            double a = lt < LiveIn ? EaseOut(lt / LiveIn) : lt < LiveIn + LiveHold ? 1 : 1 - EaseInOut((lt - LiveIn - LiveHold) / LiveOut);
            if (a > 0.003)
            {
                float slide = (float)((1 - EaseOut(lt / LiveIn)) * -16 * s);
                float px = w * 0.032f + slide, py = h * 0.045f;
                float padX = 14 * s, padY = 8 * s, dot = 7 * s, gap = 9 * s;
                float bw = padX + dot + gap + _liveW + padX, bh = _liveH + padY * 2;
                brush.Color = new Color4(0x1A / 255f, 0x18 / 255f, 0x15 / 255f, 1f);
                brush.Opacity = (float)(0.86 * a);
                dc.FillRoundedRectangle(new RoundedRectangle(new Vortice.RawRectF(px, py, px + bw, py + bh), 7 * s, 7 * s), brush);
                brush.Color = Accent;
                brush.Opacity = (float)a;
                dc.FillEllipse(new Ellipse(new System.Numerics.Vector2(px + padX + dot / 2, py + bh / 2), dot / 2, dot / 2), brush);
                DrawBitmap(dc, _live, px + padX + dot + gap, py + padY, _liveW, _liveH, (float)a);
            }
            if (lt >= LiveIn + LiveHold + LiveOut) return false;
        }
        return true;
    }

    static readonly Color4 Accent = new(0xE8 / 255f, 0x74 / 255f, 0x3B / 255f, 1f);

    static void DrawBitmap(ID2D1DeviceContext dc, D2DBitmap bmp, float x, float y, float w, float h, float opacity)
    {
        var size = bmp.PixelSize;
        dc.DrawBitmap(bmp, new Vortice.RawRectF(x, y, x + w, y + h), opacity, Vortice.Direct2D1.InterpolationMode.Linear,
            new Vortice.RawRectF(0, 0, size.Width, size.Height), null);
    }

    void EnsureResources(ID2D1DeviceContext dc, int h)
    {
        _brush ??= dc.CreateSolidColorBrush(new Color4(1, 1, 1, 1));
        if (_caption != null && _builtForHeight == h && !ReferenceEquals(_builtSpeed, SpeedLabel))
        {
            _speed?.Dispose();
            _builtSpeed = SpeedLabel;
            using var sf = Theme.SerifFont(Math.Max(10f, 24f * (h / 1080f)));
            _speed = TextBitmap(dc, _builtSpeed, sf, Theme.TextMuted, out _spdW, out _spdH);
        }
        if (_builtForHeight == h && _caption != null) return;
        ReleaseText();
        _builtForHeight = h;
        float s = h / 1080f;
        using (var f = Theme.SerifFont(Math.Max(14f, 46f * s))) _caption = TextBitmap(dc, Caption, f, Theme.Text, out _capW, out _capH);
        using (var f = Theme.SerifFont(Math.Max(10f, 24f * s))) _speed = TextBitmap(dc, _builtSpeed = SpeedLabel, f, Theme.TextMuted, out _spdW, out _spdH);
        using (var f = Theme.SerifFont(Math.Max(10f, 22f * s), FontStyle.Bold)) _live = TextBitmap(dc, "LIVE", f, Theme.Text, out _liveW, out _liveH);
    }

    /// <summary>Tekst één keer met GDI+ (Inria Serif, ingebouwd) naar een bitmap, daarna is het een GPU-textuur.</summary>
    static D2DBitmap TextBitmap(ID2D1DeviceContext dc, string text, Font font, Color color, out float w, out float h)
    {
        SizeF size;
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe))
            size = g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic);
        int bw = (int)Math.Ceiling(size.Width) + 4, bh = (int)Math.Ceiling(size.Height) + 4;
        using var bmp = new Bitmap(bw, bh, GdiPixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var b = new SolidBrush(color);
            g.DrawString(text, font, b, 2, 2, StringFormat.GenericTypographic);
        }
        var data = bmp.LockBits(new Rectangle(0, 0, bw, bh), ImageLockMode.ReadOnly, GdiPixelFormat.Format32bppPArgb);
        try
        {
            w = bw; h = bh;
            return dc.CreateBitmap(new SizeI(bw, bh), data.Scan0, (uint)data.Stride,
                new BitmapProperties1(new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.None));
        }
        finally { bmp.UnlockBits(data); }
    }

    void ReleaseText()
    {
        _caption?.Dispose(); _caption = null;
        _speed?.Dispose(); _speed = null;
        _live?.Dispose(); _live = null;
    }

    public void Dispose()
    {
        ReleaseText();
        _brush?.Dispose(); _brush = null;
    }
}
