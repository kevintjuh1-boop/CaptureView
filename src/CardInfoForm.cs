namespace CaptureView;

/// <summary>
/// Overzicht van wat de capturekaart kan: per resolutie de hoogste fps per formaat,
/// plus een korte samenvatting. Geopend via "Details" in het instellingenpaneel.
/// </summary>
sealed class CardInfoForm : Form
{
    const int W = 600, Pad = 20, RowH = 28, MaxRes = 10;

    string _device = "";
    string _activeKey = "";
    IReadOnlyList<VideoMode> _modes = [];
    List<(int W, int H)> _res = [];
    List<string> _formats = [];
    Rectangle _closeRect;
    bool _hoverClose;

    readonly Font _title = Theme.SerifFont(22f, FontStyle.Bold);
    readonly Font _section = Theme.SerifFont(15f, FontStyle.Bold);
    readonly Font _body = Theme.SansFont(13.5f);
    readonly Font _small = Theme.SansFont(12f);
    readonly Font _icon = Theme.IconFont(14f);

    public CardInfoForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Background;
        DoubleBuffered = true;
        KeyPreview = true;
        Width = W;
        Height = 200;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(Handle, rounded: true);
    }

    public void SetData(string device, IReadOnlyList<VideoMode> modes, string activeKey)
    {
        _device = device; _modes = modes; _activeKey = activeKey;
        _res = modes.Select(m => (m.Width, m.Height)).Distinct()
            .OrderByDescending(r => (long)r.Width * r.Height).Take(MaxRes).ToList();
        string[] order = ["NV12", "YUY2", "P010", "MJPG", "H264"];
        _formats = modes.Select(m => m.FormatName).Distinct()
            .OrderBy(f => Array.IndexOf(order, f) is var i and >= 0 ? i : 99).ThenBy(f => f).ToList();
        Height = Pad + 66 + Summary().Count * 22 + 20 + 28 + RowH * (_res.Count + 1) + 20 + 40 + Pad;
        Invalidate();
    }

    List<(string Label, string Value)> Summary()
    {
        var list = new List<(string, string)>();
        if (_modes.Count == 0) { list.Add(("Status", "Geen kaart gevonden")); return list; }
        var wide = _modes.Where(m => m.Width * 9 == m.Height * 16).ToList();
        var maxRes = (wide.Count > 0 ? wide : _modes.ToList()).MaxBy(m => (long)m.Width * m.Height)!;
        var fastest = _modes.MaxBy(m => (m.Fps, (long)m.Width * m.Height))!;
        var bestRaw = _modes.Where(m => m.IsUncompressed && m.Fps >= 49.5).MaxBy(m => ((long)m.Width * m.Height, m.Fps));
        var active = _modes.FirstOrDefault(m => m.Key == _activeKey);
        list.Add(("Hoogste 16:9", $"{maxRes.Width} × {maxRes.Height}{(maxRes.ResolutionLabel.Length > 0 ? $" ({maxRes.ResolutionLabel})" : "")} tot {_modes.Where(m => m.Width == maxRes.Width && m.Height == maxRes.Height).Max(m => m.Fps):0.##} fps"));
        list.Add(("Hoogste fps", $"{fastest.Fps:0.##} fps bij {fastest.Width} × {fastest.Height}"));
        list.Add(("Ongecomprimeerd vloeiend", bestRaw == null ? "geen (alleen gecomprimeerd)" : $"tot {bestRaw.Width} × {bestRaw.Height} @ {bestRaw.Fps:0.##} ({bestRaw.FormatName})"));
        list.Add(("Formaten", string.Join(", ", _formats)));
        list.Add(("HDR (10-bit)", _formats.Contains("P010") ? "ja (P010)" : "niet aangeboden"));
        list.Add(("Nu in gebruik", active == null ? "—" : active.Label));
        return list;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g);
        g.Clear(Theme.Background);
        using (var border = new Pen(Theme.Border)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        using var text = new SolidBrush(Theme.Text);
        using var muted = new SolidBrush(Theme.TextMuted);
        using var faint = new SolidBrush(Theme.TextFaint);
        using var accent = new SolidBrush(Theme.Accent);

        _closeRect = new Rectangle(W - Pad - 24, Pad, 24, 24);
        g.DrawString("Capturekaart", _title, text, Pad - 2, Pad - 4);
        g.DrawString(Theme.IconClose, _icon, _hoverClose ? text : muted, _closeRect.X + 4, _closeRect.Y + 5);
        g.DrawString(string.IsNullOrEmpty(_device) ? "Geen kaart" : _device, _small, muted, Pad, Pad + 34);

        int y = Pad + 66;
        foreach (var (label, value) in Summary())
        {
            g.DrawString(label, _body, muted, Pad, y);
            g.DrawString(value, _body, text, Pad + 190, y);
            y += 22;
        }
        y += 20;

        g.DrawString("Hoogste fps per resolutie", _section, text, Pad - 1, y);
        y += 28;
        if (_formats.Count == 0) return;
        int resW = 190;
        int colW = Math.Min(90, (W - 2 * Pad - resW) / _formats.Count);
        for (int c = 0; c < _formats.Count; c++)
            g.DrawString(_formats[c], _small, muted, Pad + resW + c * colW, y + 6);
        using (var sep = new Pen(Theme.Border)) g.DrawLine(sep, Pad, y + RowH - 2, W - Pad, y + RowH - 2);
        y += RowH;

        foreach (var (rw, rh) in _res)
        {
            bool wide = rw * 9 == rh * 16;
            g.DrawString($"{rw} × {rh}", _body, wide ? text : muted, Pad, y + 4);
            g.DrawString(VideoMode.ResLabel(rw, rh), _small, faint, Pad + 96, y + 5.5f);
            for (int c = 0; c < _formats.Count; c++)
            {
                var best = _modes.Where(m => m.Width == rw && m.Height == rh && m.FormatName == _formats[c]).MaxBy(m => m.Fps);
                float x = Pad + resW + c * colW;
                if (best == null) { g.DrawString("—", _body, faint, x, y + 4); continue; }
                bool active = _modes.Any(m => m.Key == _activeKey && m.Width == rw && m.Height == rh && m.FormatName == _formats[c]);
                if (active)
                {
                    using var p = Theme.RoundRect(new RectangleF(x - 6, y + 1, colW - 8, RowH - 4), 5);
                    using var b = new SolidBrush(Theme.AccentSoft);
                    g.FillPath(b, p);
                }
                g.DrawString($"{best.Fps:0.##}", _body, active ? accent : text, x, y + 4);
            }
            y += RowH;
        }
        y += 12;
        g.DrawString("Gemarkeerd: de stand die nu actief is. Grijs: geen 16:9. Dit is wat de kaart\naanbiedt; of hij het echt haalt hangt af van de kaart en de USB-bandbreedte.", _small, faint, Pad, y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool h = _closeRect.Contains(e.Location);
        if (h != _hoverClose) { _hoverClose = h; Invalidate(); }
        Cursor = h ? Cursors.Hand : Cursors.Default;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_closeRect.Contains(e.Location)) { Hide(); return; }
        ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.Escape) { Hide(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _title.Dispose(); _section.Dispose(); _body.Dispose(); _small.Dispose(); _icon.Dispose(); }
        base.Dispose(disposing);
    }
}
