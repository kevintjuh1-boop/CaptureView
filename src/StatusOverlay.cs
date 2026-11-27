namespace CaptureView;

/// <summary>
/// Kleine statusbalk als apart venster boven het beeld. Omdat het een eigen venster is,
/// neemt Discord hem niet mee als je alleen het CaptureView-venster deelt.
/// </summary>
sealed class StatusOverlay : Form
{
    public record Item(string Text, Color Color, bool Icon = false, bool Joined = false);

    Item[] _items = [];
    readonly Font _font = Theme.SansFont(13f);
    readonly Font _icon = Theme.IconFont(13f);
    Color _dot = Theme.TextFaint;
    bool _pulse;

    public StatusOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Background;
        DoubleBuffered = true;
        Height = 30;
        Width = 300;
        Cursor = Cursors.Hand;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /*WS_EX_NOACTIVATE*/ | 0x00000080 /*WS_EX_TOOLWINDOW*/;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(Handle, rounded: true);
    }

    public void SetContent(Color dot, bool pulse, Item[] items)
    {
        _dot = dot;
        _pulse = pulse;
        _items = items;
        using var g = CreateGraphics();
        float w = 30;
        foreach (var it in items)
            w += g.MeasureString(it.Text, it.Icon ? _icon : _font, PointF.Empty, StringFormat.GenericTypographic).Width + 16;
        Width = (int)Math.Ceiling(w + 4);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(Theme.Background);
        using (var pen = new Pen(Theme.Border))
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        // signaal-lampje
        float cy = Height / 2f;
        if (_pulse)
            using (var halo = new SolidBrush(Color.FromArgb(60, _dot)))
                g.FillEllipse(halo, 9, cy - 7, 14, 14);
        using (var b = new SolidBrush(_dot))
            g.FillEllipse(b, 12, cy - 4, 8, 8);

        float x = 30;
        bool first = true;
        foreach (var it in _items)
        {
            if (it.Joined) x -= 10;
            else if (!first)
            {
                using var sep = new SolidBrush(Theme.Border);
                g.FillRectangle(sep, x - 8, cy - 6, 1, 12);
            }
            first = false;
            var font = it.Icon ? _icon : _font;
            var size = g.MeasureString(it.Text, font, PointF.Empty, StringFormat.GenericTypographic);
            using var brush = new SolidBrush(it.Color);
            g.DrawString(it.Text, font, brush, x, cy - size.Height / 2f + (it.Icon ? 1 : 0), StringFormat.GenericTypographic);
            x += size.Width + 16;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _font.Dispose(); _icon.Dispose(); }
        base.Dispose(disposing);
    }
}
