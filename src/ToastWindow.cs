namespace CaptureView;

/// <summary>
/// Klein, rustig meldingsvenster ("Moment bewaard") rechtsboven in het beeld. Eigen venster zonder focus
/// (zoals de statusbalk), dus je vrienden in Discord zien het niet. Vervaagt zelf in en uit.
/// </summary>
sealed class ToastWindow : Form
{
    readonly Font _title = Theme.SerifFont(16f, FontStyle.Bold);
    readonly Font _sub = Theme.SansFont(12f);
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    string _text = "", _detail = "";
    Color _dot = Theme.Accent;
    double _shownAt;
    Func<Rectangle>? _anchor;
    static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    const double FadeIn = 0.18, Hold = 2.6, FadeOut = 0.45;

    public ToastWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Background;
        DoubleBuffered = true;
        Opacity = 0;
        Size = new Size(260, 58);
        _timer.Tick += (_, _) => Animate();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /*NOACTIVATE*/ | 0x00000080 /*TOOLWINDOW*/ | 0x00000020 /*TRANSPARENT: klikken gaan erdoorheen*/;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(Handle, rounded: true);
    }

    /// <summary>Toon een melding; <paramref name="anchor"/> geeft de schermrechthoek van het beeld.</summary>
    public void Pop(Form owner, Func<Rectangle> anchor, string text, string detail, bool warn = false)
    {
        _anchor = anchor;
        _text = text; _detail = detail;
        _dot = warn ? Theme.Warn : Theme.Accent;
        using (var g = CreateGraphics())
        {
            float w = Math.Max(g.MeasureString(text, _title).Width, g.MeasureString(detail, _sub).Width);
            Width = (int)Math.Ceiling(w) + 52;
        }
        _shownAt = Clock.Elapsed.TotalSeconds;
        Place(0);
        if (!Visible) Show(owner);
        Invalidate();
        _timer.Start();
    }

    void Place(double t)
    {
        if (_anchor == null) return;
        var r = _anchor();
        int slide = (int)Math.Round((1 - t) * -8);
        Location = new Point(r.Right - Width - 16, r.Top + 16 + slide);
    }

    void Animate()
    {
        double e = Clock.Elapsed.TotalSeconds - _shownAt;
        double ease(double x) => 1 - Math.Pow(1 - Math.Clamp(x, 0, 1), 3);
        if (e < FadeIn) { Opacity = 0.97 * ease(e / FadeIn); Place(ease(e / FadeIn)); }
        else if (e < FadeIn + Hold) { Opacity = 0.97; Place(1); }
        else if (e < FadeIn + Hold + FadeOut) Opacity = 0.97 * (1 - ease((e - FadeIn - Hold) / FadeOut));
        else { _timer.Stop(); Opacity = 0; Hide(); }
    }

    /// <summary>Meebewegen met het hoofdvenster.</summary>
    public void Reposition() { if (Visible) Place(1); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(Theme.Background);
        using (var pen = new Pen(Theme.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        using (var dot = new SolidBrush(_dot)) g.FillEllipse(dot, 16, 17, 8, 8);
        using var text = new SolidBrush(Theme.Text);
        using var muted = new SolidBrush(Theme.TextMuted);
        g.DrawString(_text, _title, text, 32, 9);
        g.DrawString(_detail, _sub, muted, 33, 32);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _title.Dispose(); _sub.Dispose(); }
        base.Dispose(disposing);
    }
}
