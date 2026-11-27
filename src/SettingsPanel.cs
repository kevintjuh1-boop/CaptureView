namespace CaptureView;

/// <summary>
/// Compact instellingenpaneel (apart venster, dus niet zichtbaar in de Discord-stream).
/// Volledig zelf getekend: lijst met beeldstanden, geluid aan/uit, volume, vertraging.
/// </summary>
sealed class SettingsPanel : Form
{
    public event Action<string>? ModeSelected;
    public event Action<bool>? MuteChanged;
    public event Action<float>? VolumeChanged;
    public event Action<int>? DelayChanged;
    public event Action? ReconnectClicked;
    public event Action? UpdateClicked;

    const int W = 400;
    const int Pad = 20;
    const int RowH = 36;
    const int MaxRows = 5;

    IReadOnlyList<VideoMode> _modes = [];
    string _selectedKey = "auto";
    string _activeKey = "";
    string _device = "";
    string _videoStatus = "";
    string _audioStatus = "";
    bool _muted;
    float _volume = 1f;
    int _delay;
    int _scroll;
    int _hoverRow = -2;
    string? _drag;

    readonly Font _title = Theme.SerifFont(24f, FontStyle.Bold);
    readonly Font _section = Theme.SerifFont(15f, FontStyle.Bold);
    readonly Font _body = Theme.SansFont(13.5f);
    readonly Font _small = Theme.SansFont(12f);
    readonly Font _icon = Theme.IconFont(14f);
    readonly Font _kbd = Theme.SansFont(11.5f);

    Rectangle _closeRect, _listRect, _muteRect, _volRect, _delayRect, _reconnectRect, _updateRect;
    string _updateLabel = "";
    bool _updateClickable, _hoverUpdate;

    public SettingsPanel()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Background;
        DoubleBuffered = true;
        KeyPreview = true;
        Width = W;
        Layout2();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW (subtiel)
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(Handle, rounded: true);
    }

    public void SetModes(string device, IReadOnlyList<VideoMode> modes)
    {
        _device = device;
        _modes = modes;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, modes.Count + 1 - MaxRows));
        Layout2();
        Invalidate();
    }

    public void SetState(string selectedKey, string activeKey, string videoStatus, string audioStatus, bool muted, float volume, int delay)
    {
        if (_drag == null) { _volume = volume; _delay = delay; }
        bool changed = _selectedKey != selectedKey || _activeKey != activeKey || _videoStatus != videoStatus
                       || _audioStatus != audioStatus || _muted != muted;
        _selectedKey = selectedKey; _activeKey = activeKey; _videoStatus = videoStatus;
        _audioStatus = audioStatus; _muted = muted;
        if (changed) Invalidate();
    }

    /// <summary>Versieregel, of de knop "Bijwerken naar x" als clickable.</summary>
    public void SetUpdate(string label, bool clickable)
    {
        if (label == _updateLabel && clickable == _updateClickable) return;
        _updateLabel = label; _updateClickable = clickable;
        if (!clickable) _hoverUpdate = false;
        Invalidate();
    }

    int RowCount => _modes.Count + 1;

    void Layout2()
    {
        int y = Pad;
        _closeRect = new Rectangle(W - Pad - 24, y, 24, 24);
        y += 66;                                  // titel + bron
        y += 28;                                  // sectiekop beeld
        int rows = Math.Min(MaxRows, Math.Max(1, RowCount));
        _listRect = new Rectangle(Pad - 6, y, W - 2 * Pad + 12, rows * RowH);
        y += _listRect.Height + 20;
        y += 28;                                  // sectiekop geluid
        _muteRect = new Rectangle(Pad, y, W - 2 * Pad, 32); y += 40;
        _volRect = new Rectangle(Pad, y, W - 2 * Pad, 40); y += 48;
        _delayRect = new Rectangle(Pad, y, W - 2 * Pad, 40); y += 56;
        y += 28;                                  // sectiekop hoogtepunten
        _hlRect = new Rectangle(Pad, y, W - 2 * Pad, 32); y += 40;
        _sensRect = new Rectangle(Pad, y, W - 2 * Pad, 40); y += 48;
        _clipsRect = new Rectangle(Pad, y, (W - 2 * Pad - 20) / 2, 40);
        _diskRect = new Rectangle(_clipsRect.Right + 20, y, (W - 2 * Pad - 20) / 2, 40); y += 56;
        _reconnectRect = new Rectangle(Pad, y, 160, 32);
        _updateRect = new Rectangle(W - Pad - 190, y, 190, 32);
        y += 32 + 20;
        y += 104;                                 // sneltoetsen
        Height = y;
    }

    // ---------- tekenen ----------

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

        // Kop
        g.DrawString("CaptureView", _title, text, Pad - 2, Pad - 4);
        g.DrawString(Theme.IconClose, _icon, _hoverClose ? text : muted, _closeRect.X + 4, _closeRect.Y + 5);
        string src = string.IsNullOrEmpty(_device) ? "Geen kaart" : _device;
        g.DrawString(src, _small, muted, Pad, Pad + 34);
        var dotColor = _videoStatus == "Live" ? Theme.Accent : Theme.TextFaint;
        using (var dot = new SolidBrush(dotColor))
        {
            float sx = Pad + g.MeasureString(src, _small).Width + 6;
            g.FillEllipse(dot, sx, Pad + 40, 6, 6);
            g.DrawString(_videoStatus, _small, _videoStatus == "Live" ? accent : muted, sx + 10, Pad + 34);
        }

        // Beeldstand
        int y = _listRect.Y - 28;
        g.DrawString("Beeldstand", _section, text, Pad - 1, y);
        DrawList(g, text, muted, accent);

        // Geluid
        y = _muteRect.Y - 28;
        g.DrawString("Geluid", _section, text, Pad - 1, y);
        if (!string.IsNullOrEmpty(_audioStatus))
        {
            var sz = g.MeasureString(_audioStatus, _small);
            g.DrawString(_audioStatus, _small, muted, W - Pad - sz.Width, y + 3);
        }
        DrawToggle(g, _muteRect, "Geluid afspelen", !_muted, text);
        DrawSlider(g, _volRect, "Volume", $"{Math.Round(_volume * 100)}%", _volume, text, muted);
        DrawSlider(g, _delayRect, "Geluid vertragen", _delay == 0 ? "uit" : $"{_delay} ms", _delay / 300f, text, muted);
        DrawHighlights(g, text, muted);

        // Knop
        using (var path = Theme.RoundRect(_reconnectRect, 6))
        using (var bg = new SolidBrush(_hoverReconnect ? Theme.SurfaceHover : Theme.Surface))
        using (var pen = new Pen(Theme.Border))
        {
            g.FillPath(bg, path);
            g.DrawPath(pen, path);
        }
        var lbl = "Opnieuw verbinden";
        var ls = g.MeasureString(lbl, _body);
        g.DrawString(lbl, _body, text, _reconnectRect.X + (_reconnectRect.Width - ls.Width) / 2, _reconnectRect.Y + (_reconnectRect.Height - ls.Height) / 2);

        // Versie / bijwerken
        if (_updateLabel.Length > 0)
        {
            var uf = _updateClickable ? _body : _small;
            var us = g.MeasureString(_updateLabel, uf);
            if (_updateClickable)
            {
                using var path = Theme.RoundRect(_updateRect, 6);
                using var bg = new SolidBrush(_hoverUpdate ? Theme.Accent : Theme.AccentSoft);
                g.FillPath(bg, path);
            }
            float ux = _updateClickable ? _updateRect.X + (_updateRect.Width - us.Width) / 2 : _updateRect.Right - us.Width;
            using var ub = new SolidBrush(_updateClickable ? (_hoverUpdate ? Theme.Background : Theme.Accent) : Theme.TextFaint);
            g.DrawString(_updateLabel, uf, ub, ux, _updateRect.Y + (_updateRect.Height - us.Height) / 2);
        }

        // Sneltoetsen
        int ky = _reconnectRect.Bottom + 22;
        using (var sep = new Pen(Theme.Border)) g.DrawLine(sep, Pad, ky - 10, W - Pad, ky - 10);
        (string k, string d)[] keys = [("F11", "volledig scherm"), ("M", "geluid"), ("S", "statusbalk"), ("Tab", "dit paneel"), ("1", "ware grootte"), ("R", "nog een keer"), ("B", "moment bewaren"), ("Esc", "terug")];
        float kx = Pad; float row = ky;
        foreach (var (k, d) in keys)
        {
            float kw = g.MeasureString(k, _kbd).Width + 8;
            float dw = g.MeasureString(d, _small).Width;
            if (kx + kw + dw + 4 > W - Pad) { kx = Pad; row += 26; }
            var kr = new RectangleF(kx, row, kw, 20);
            using (var p = Theme.RoundRect(kr, 4))
            using (var b = new SolidBrush(Theme.Surface))
            using (var pen = new Pen(Theme.Border))
            { g.FillPath(b, p); g.DrawPath(pen, p); }
            g.DrawString(k, _kbd, text, kx + 4, row + 2);
            g.DrawString(d, _small, muted, kx + kw + 4, row + 1);
            kx += kw + dw + 18;
        }
    }

    string AutoSubtitle()
    {
        var best = _modes.Count > 0 ? _modes[0] : null;
        return best == null ? "Beste stand van de kaart" : $"Beste: {best.Label}";
    }

    void DrawList(Graphics g, Brush text, Brush muted, Brush accent)
    {
        var clip = g.Clip;
        g.SetClip(_listRect);
        int visible = _listRect.Height / RowH;
        for (int i = 0; i < visible; i++)
        {
            int idx = i + _scroll - 1; // -1 = automatisch
            if (idx >= _modes.Count) break;
            var r = new Rectangle(_listRect.X, _listRect.Y + i * RowH, _listRect.Width, RowH - 2);
            string key = idx < 0 ? "auto" : _modes[idx].Key;
            bool selected = key == _selectedKey;
            bool hover = _hoverRow == idx;
            if (selected || hover)
            {
                using var p = Theme.RoundRect(r, 6);
                using var b = new SolidBrush(selected ? Theme.AccentSoft : Theme.SurfaceHover);
                g.FillPath(b, p);
            }
            float ty = r.Y + (r.Height - 18) / 2f;
            if (idx < 0)
            {
                g.DrawString("Automatisch", _body, text, r.X + 10, ty);
                float aw = g.MeasureString("Automatisch", _body).Width;
                g.DrawString(AutoSubtitle(), _small, muted, r.X + 14 + aw, ty + 1.5f);
            }
            else
            {
                var m = _modes[idx];
                g.DrawString($"{m.Width} × {m.Height}", _body, text, r.X + 10, ty);
                g.DrawString($"{m.Fps:0.##} fps", _body, text, r.X + 130, ty);
                g.DrawString(m.FormatName, _small, muted, r.X + 210, ty + 1.5f);
                if (m.Key == _activeKey && _selectedKey == "auto")
                    g.DrawString("actief", _small, accent, r.X + 270, ty + 1.5f);
            }
            if (selected) g.DrawString(Theme.IconCheck, _icon, accent, r.Right - 28, r.Y + (r.Height - 14) / 2f);
        }
        g.Clip = clip;

        // Scrollindicator
        if (RowCount > visible)
        {
            float frac = (float)visible / RowCount;
            float h = Math.Max(20, _listRect.Height * frac);
            float top = _listRect.Y + (_listRect.Height - h) * _scroll / Math.Max(1, RowCount - visible);
            using var b = new SolidBrush(Theme.Border);
            using var p = Theme.RoundRect(new RectangleF(_listRect.Right + 2, top, 3, h), 1.5f);
            g.FillPath(b, p);
        }
    }

    void DrawToggle(Graphics g, Rectangle r, string label, bool on, Brush text)
    {
        g.DrawString(label, _body, text, r.X, r.Y + 6);
        var sw = new RectangleF(r.Right - 40, r.Y + 6, 40, 22);
        using (var p = Theme.RoundRect(sw, 11))
        using (var b = new SolidBrush(on ? Theme.Accent : Theme.Surface))
        using (var pen = new Pen(on ? Theme.Accent : Theme.Border))
        { g.FillPath(b, p); g.DrawPath(pen, p); }
        float kx = on ? sw.Right - 19 : sw.X + 3;
        using var knob = new SolidBrush(on ? Theme.Background : Theme.TextMuted);
        g.FillEllipse(knob, kx, sw.Y + 3, 16, 16);
    }

    void DrawSlider(Graphics g, Rectangle r, string label, string value, float frac, Brush text, Brush muted)
    {
        g.DrawString(label, _body, text, r.X, r.Y);
        var vs = g.MeasureString(value, _small);
        g.DrawString(value, _small, muted, r.Right - vs.Width, r.Y + 2);
        float ty = r.Y + 30;
        var track = new RectangleF(r.X, ty - 2, r.Width, 4);
        using (var p = Theme.RoundRect(track, 2)) using (var b = new SolidBrush(Theme.Surface)) g.FillPath(b, p);
        var fill = new RectangleF(r.X, ty - 2, r.Width * frac, 4);
        if (fill.Width > 1)
            using (var p = Theme.RoundRect(fill, 2)) using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
        using var knob = new SolidBrush(Theme.Text);
        g.FillEllipse(knob, r.X + r.Width * frac - 7, ty - 7, 14, 14);
    }

    // ---------- muis ----------

    bool _hoverClose, _hoverReconnect;

    int RowAt(Point p)
    {
        if (!_listRect.Contains(p)) return -2;
        int i = (p.Y - _listRect.Y) / RowH + _scroll - 1;
        return i < _modes.Count ? i : -2;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag != null) { DragTo(e.X); return; }
        int row = RowAt(e.Location);
        bool hc = _closeRect.Contains(e.Location), hr = _reconnectRect.Contains(e.Location);
        bool hu = _updateClickable && _updateRect.Contains(e.Location);
        if (row != _hoverRow || hc != _hoverClose || hr != _hoverReconnect || hu != _hoverUpdate)
        {
            _hoverRow = row; _hoverClose = hc; _hoverReconnect = hr; _hoverUpdate = hu;
            Invalidate();
        }
        bool clickable = row != -2 || hc || hr || hu || _muteRect.Contains(e.Location) || _hlRect.Contains(e.Location) || SliderHit(e.Location) != null;
        Cursor = clickable ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverRow = -2; _hoverClose = _hoverReconnect = false;
        Invalidate();
    }

    string? SliderHit(Point p)
    {
        var v = Rectangle.Inflate(new Rectangle(_volRect.X, _volRect.Y + 20, _volRect.Width, 20), 6, 4);
        var d = Rectangle.Inflate(new Rectangle(_delayRect.X, _delayRect.Y + 20, _delayRect.Width, 20), 6, 4);
        if (v.Contains(p)) return "vol";
        if (d.Contains(p)) return "delay";
        foreach (var (name, r) in new[] { ("sens", _sensRect), ("clips", _clipsRect), ("disk", _diskRect) })
            if (Rectangle.Inflate(new Rectangle(r.X, r.Y + 20, r.Width, 20), 6, 4).Contains(p)) return name;
        return null;
    }

    // ---------- hoogtepunten ----------

    public event Action<bool>? HighlightsToggled;
    public event Action<int, int, int>? HighlightLimitsChanged; // gevoeligheid, max clips, schijf-MB
    Rectangle _hlRect, _sensRect, _clipsRect, _diskRect;
    bool _hlOn = true;
    int _sens = 5, _maxClips = 20, _diskMb = 4000;
    string _hlStatus = "";

    public void SetHighlights(bool on, int sens, int maxClips, int diskMb, string status)
    {
        if (_drag == null) { _sens = sens; _maxClips = maxClips; _diskMb = diskMb; }
        if (_hlOn == on && _hlStatus == status) return;
        _hlOn = on; _hlStatus = status;
        Invalidate();
    }

    static readonly int[] DiskSteps = [500, 1000, 2000, 4000, 8000, 16000, 32000];
    static string DiskLabel(int mb) => mb >= 1000 ? $"{mb / 1000.0:0.#} GB" : $"{mb} MB";

    void DrawHighlights(Graphics g, Brush text, Brush muted)
    {
        int y = _hlRect.Y - 28;
        g.DrawString("Hoogtepunten", _section, text, Pad - 1, y);
        if (_hlStatus.Length > 0)
        {
            var sz = g.MeasureString(_hlStatus, _small);
            g.DrawString(_hlStatus, _small, muted, W - Pad - sz.Width, y + 3);
        }
        DrawToggle(g, _hlRect, "Automatisch bewaren", _hlOn, text);
        DrawSlider(g, _sensRect, "Gevoeligheid", $"{_sens} / 10", (_sens - 1) / 9f, text, muted);
        DrawSlider(g, _clipsRect, "Per sessie", $"max {_maxClips}", (_maxClips - 5) / 45f, text, muted);
        int di = Math.Max(0, Array.IndexOf(DiskSteps, _diskMb));
        DrawSlider(g, _diskRect, "Schijfruimte", DiskLabel(_diskMb), di / (float)(DiskSteps.Length - 1), text, muted);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_closeRect.Contains(e.Location)) { Hide(); return; }
        if (_reconnectRect.Contains(e.Location)) { ReconnectClicked?.Invoke(); return; }
        if (_updateClickable && _updateRect.Contains(e.Location)) { UpdateClicked?.Invoke(); return; }
        if (_muteRect.Contains(e.Location)) { _muted = !_muted; MuteChanged?.Invoke(_muted); Invalidate(); return; }
        if (_hlRect.Contains(e.Location)) { _hlOn = !_hlOn; HighlightsToggled?.Invoke(_hlOn); Invalidate(); return; }
        var s = SliderHit(e.Location);
        if (s != null) { _drag = s; Capture = true; DragTo(e.X); return; }
        int row = RowAt(e.Location);
        if (row != -2)
        {
            _selectedKey = row < 0 ? "auto" : _modes[row].Key;
            ModeSelected?.Invoke(_selectedKey);
            Invalidate();
            return;
        }
        // Op een lege plek: paneel verslepen
        NativeDrag();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag == "delay") DelayChanged?.Invoke(_delay);
        if (_drag is "sens" or "clips" or "disk") HighlightLimitsChanged?.Invoke(_sens, _maxClips, _diskMb);
        _drag = null;
        Capture = false;
    }

    void DragTo(int x)
    {
        var r = _drag switch { "vol" => _volRect, "sens" => _sensRect, "clips" => _clipsRect, "disk" => _diskRect, _ => _delayRect };
        float f = Math.Clamp((x - r.X) / (float)r.Width, 0f, 1f);
        if (_drag == "vol") { _volume = f; VolumeChanged?.Invoke(f); }
        else if (_drag == "sens") _sens = 1 + (int)Math.Round(f * 9);
        else if (_drag == "clips") _maxClips = 5 + (int)Math.Round(f * 45);
        else if (_drag == "disk") _diskMb = DiskSteps[(int)Math.Round(f * (DiskSteps.Length - 1))];
        else { _delay = (int)Math.Round(f * 300 / 5) * 5; }
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int visible = _listRect.Height / RowH;
        _scroll = Math.Clamp(_scroll - Math.Sign(e.Delta), 0, Math.Max(0, RowCount - visible));
        _hoverRow = RowAt(PointToClient(MousePosition));
        Invalidate();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    void NativeDrag() { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is Keys.Escape or Keys.Tab) { Hide(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _title.Dispose(); _section.Dispose(); _body.Dispose(); _small.Dispose(); _icon.Dispose(); _kbd.Dispose(); }
        base.Dispose(disposing);
    }
}
