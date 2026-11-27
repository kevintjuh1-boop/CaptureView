using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;

namespace CaptureView;

/// <summary>Alles wat op de sessiekaart komt (losgekoppeld van de live tracker).</summary>
sealed class SessionSummary : IDisposable
{
    public required DateTime Start { get; init; }
    public required DateTime End { get; init; }
    public required TimeSpan LiveTime { get; init; }
    public Bitmap? Best { get; init; }
    public DateTime BestAt { get; init; }
    public List<(Bitmap image, DateTime at, string label)> Moments { get; init; } = [];
    public required string Folder { get; init; }
    public int SavedClips { get; init; }

    public void Dispose()
    {
        Best?.Dispose();
        foreach (var m in Moments) m.image.Dispose();
    }
}

/// <summary>
/// Tekent de sessiekaart als PNG: speeltijd, het scherpste beeld, de top 3 momenten en (als ingevuld)
/// de naam van het spel. In de stijl van de app: warm donker, Inria Serif, accent #E8743B, geen schaduwen.
/// </summary>
static class SessionCard
{
    const int W = 1280, Pad = 48, Gap = 16;
    static readonly CultureInfo Nl = new("nl-NL");

    public static string Duration(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return $"{Math.Max(1, (int)t.TotalSeconds)} s";
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes} min";
        return $"{(int)t.TotalHours} u {t.Minutes:00} min";
    }

    public static Bitmap Render(SessionSummary s, string game)
    {
        int heroW = W - 2 * Pad, heroH = heroW * 9 / 16;
        int thumbW = (heroW - 2 * Gap) / 3, thumbH = thumbW * 9 / 16;
        bool hasMoments = s.Moments.Count > 0;
        int headerH = 150;
        int h = Pad + headerH + (s.Best != null ? heroH + 18 + 28 : 0)
              + (hasMoments ? 40 + 34 + thumbH + 34 : 0) + 30 + Pad;

        var bmp = new Bitmap(W, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        Theme.Prepare(g);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Theme.Background);

        using var text = new SolidBrush(Theme.Text);
        using var muted = new SolidBrush(Theme.TextMuted);
        using var faint = new SolidBrush(Theme.TextFaint);
        using var accent = new SolidBrush(Theme.Accent);
        using var kicker = Theme.SansFont(14f);
        using var title = Theme.SerifFont(52f, FontStyle.Bold);
        using var sub = Theme.SansFont(17f);
        using var big = Theme.SerifFont(46f, FontStyle.Bold);
        using var section = Theme.SerifFont(24f, FontStyle.Bold);
        using var small = Theme.SansFont(14f);

        // ---- kop ----
        int y = Pad;
        g.FillEllipse(accent, Pad, y + 6, 8, 8);
        g.DrawString("CAPTUREVIEW  ·  SESSIE", kicker, accent, Pad + 16, y);
        string heading = string.IsNullOrWhiteSpace(game) ? "Speelsessie" : game.Trim();
        g.DrawString(Fit(g, heading, title, W - 2 * Pad - 330), title, text, Pad - 4, y + 26);
        string when = $"{s.Start.ToString("dddd d MMMM yyyy", Nl)}  ·  {s.Start:HH:mm}–{s.End:HH:mm}";
        g.DrawString(when, sub, muted, Pad, y + 100);

        // speeltijd rechts
        string dur = Duration(s.LiveTime);
        var ds = g.MeasureString(dur, big);
        g.DrawString(dur, big, text, W - Pad - ds.Width + 6, y + 30);
        var ls = g.MeasureString("speeltijd", sub);
        g.DrawString("speeltijd", sub, muted, W - Pad - ls.Width + 4, y + 100);
        y += headerH;

        // ---- scherpste beeld ----
        if (s.Best != null)
        {
            var r = new Rectangle(Pad, y, heroW, heroH);
            DrawImage(g, s.Best, r, 12);
            y += heroH + 18;
            g.DrawString("Scherpste beeld", small, muted, Pad, y);
            var at = $"{s.BestAt:HH:mm}";
            var ats = g.MeasureString(at, small);
            g.DrawString(at, small, faint, W - Pad - ats.Width, y);
            y += 28;
        }

        // ---- momenten ----
        if (hasMoments)
        {
            y += 22;
            g.DrawString(s.Moments.Count == 1 ? "Moment" : $"Top {s.Moments.Count} momenten", section, text, Pad - 2, y);
            y += 52;
            for (int i = 0; i < s.Moments.Count; i++)
            {
                var (img, at, label) = s.Moments[i];
                var r = new Rectangle(Pad + i * (thumbW + Gap), y, thumbW, thumbH);
                DrawImage(g, img, r, 10);
                g.DrawString($"{at:HH:mm:ss}", small, text, r.X, r.Bottom + 10);
                var lw = g.MeasureString(label, small).Width;
                g.DrawString(label, small, muted, r.Right - lw, r.Bottom + 10);
            }
            y += thumbH + 34;
        }

        // ---- voet ----
        y += 14;
        using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, Pad, y, W - Pad, y);
        string foot = s.SavedClips switch { 0 => "Geen clips bewaard", 1 => "1 clip bewaard", var n => $"{n} clips bewaard" };
        g.DrawString(foot, small, faint, Pad, y + 12);
        return bmp;
    }

    static string Fit(Graphics g, string s, Font f, float max)
    {
        if (g.MeasureString(s, f).Width <= max) return s;
        while (s.Length > 1 && g.MeasureString(s + "…", f).Width > max) s = s[..^1];
        return s.TrimEnd() + "…";
    }

    /// <summary>Beeld in een afgeronde rechthoek met een dunne rand (geen schaduw).</summary>
    static void DrawImage(Graphics g, Image img, Rectangle r, float radius)
    {
        using var path = Theme.RoundRect(r, radius);
        var clip = g.Clip;
        g.SetClip(path);
        g.DrawImage(img, r);
        g.Clip = clip;
        using var pen = new Pen(Color.FromArgb(70, Theme.Text), 1f);
        g.DrawPath(pen, path);
    }
}
