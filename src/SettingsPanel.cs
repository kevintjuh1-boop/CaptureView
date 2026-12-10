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

    const int W = 800;        // twee kolommen van 400
    const int ColW = 400;
    const int Rx = ColW;      // linkerrand rechterkolom (de 20 px Pad links ervan is de goot)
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

    Rectangle _videoSrcRect, _audioInRect, _audioOutRect;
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
        if (_info is { Visible: true }) _info.SetData(device, modes, _activeKey);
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
        int top = y;
        const int LW = ColW - 2 * Pad, RW = W - Rx - Pad;
        _videoSrcRect = new Rectangle(Pad - 6, y, LW + 12, 32); y += 40;

        // ---- linkerkolom: beeldstand, geluid, beeld ----
        int rows = Math.Min(MaxRows, Math.Max(1, RowCount));
        _listRect = new Rectangle(Pad - 6, y, LW + 12, rows * RowH);
        _infoRect = new Rectangle(ColW - Pad - 100, _videoSrcRect.Y - 28, 100, 22);
        y += _listRect.Height + 20;
        y += 28;                                  // sectiekop geluid
        _audioInRect = new Rectangle(Pad - 6, y, LW + 12, 32); y += 36;
        _audioOutRect = new Rectangle(Pad - 6, y, LW + 12, 32); y += 40;
        _muteRect = new Rectangle(Pad, y, LW, 32); y += 40;
        _volRect = new Rectangle(Pad, y, LW, 40); y += 48;
        _delayRect = new Rectangle(Pad, y, LW, 40); y += 56;
        y += 28;                                  // sectiekop beeld
        _resetRect = new Rectangle(ColW - Pad - 80, y - 28, 80, 22);
        _sharpRect = new Rectangle(Pad, y, LW, 40); y += 48;
        _brightRect = new Rectangle(Pad, y, LW, 40); y += 48;
        _contrastRect = new Rectangle(Pad, y, LW, 40); y += 48;
        _satRect = new Rectangle(Pad, y, LW, 40); y += 48;
        _rangeRect = new Rectangle(Pad, y, LW, 32); y += 32 + Pad;
        int left = y;

        // ---- rechterkolom: hoogtepunten, clips, opstarten ----
        y = top;
        _hlRect = new Rectangle(Rx, y, RW, 32); y += 40;
        _sensRect = new Rectangle(Rx, y, RW, 40); y += 48;
        _clipsRect = new Rectangle(Rx, y, (RW - 20) / 2, 40);
        _diskRect = new Rectangle(_clipsRect.Right + 20, y, (RW - 20) / 2, 40); y += 56;
        y += 28;                                  // sectiekop clips
        _folderRect = new Rectangle(W - Pad - 90, y - 28, 90, 22);
        _galleryRect = new Rectangle(Rx - 6, y, RW + 12, ClipRows * ClipRowH);
        y += _galleryRect.Height + 20;
        y += 28;                                  // sectiekop opstarten
        _autoRect = new Rectangle(Rx, y, RW, 32); y += 40;
        _awakeRect = new Rectangle(Rx, y, RW, 32); y += 48;
        _reconnectRect = new Rectangle(Rx, y, 160, 32);
        _updateRect = new Rectangle(W - Pad - 190, y, 190, 32);
        y += 32 + 20;
        y += 104;                                 // sneltoetsen
        Height = Math.Max(left, y) + 8;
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
        int y = _videoSrcRect.Y - 28;
        g.DrawString("Beeldstand", _section, text, Pad - 1, y);
        using (var ib = new SolidBrush(_hoverInfo ? Theme.Text : Theme.TextMuted))
        {
            var isz = g.MeasureString("Kaartdetails", _small);
            g.DrawString("Kaartdetails", _small, ib, _infoRect.Right - isz.Width, _infoRect.Y + 3);
        }
        DrawPicker(g, _videoSrcRect, "Videobron", PickerValue(_videoSetting, _device, "Automatisch"), _hoverPick == "video", text, muted);
        DrawList(g, text, muted, accent);

        // Geluid
        y = _audioInRect.Y - 28;
        g.DrawString("Geluid", _section, text, Pad - 1, y);
        if (!string.IsNullOrEmpty(_audioStatus))
        {
            var sz = g.MeasureString(_audioStatus, _small);
            g.DrawString(_audioStatus, _small, muted, ColW - Pad - sz.Width, y + 3);
        }
        DrawPicker(g, _audioInRect, "Ingang", PickerValue(_audioInSetting, _audioInActive, "Automatisch"), _hoverPick == "in", text, muted);
        DrawPicker(g, _audioOutRect, "Afspelen via", PickerValue(_audioOutSetting, _audioOutActive, "Standaard"), _hoverPick == "out", text, muted);
        DrawToggle(g, _muteRect, "Geluid afspelen", !_muted, text);
        DrawSlider(g, _volRect, "Volume", $"{Math.Round(_volume * 100)}%", _volume, text, muted);
        DrawSlider(g, _delayRect, "Geluid vertragen", _delay == 0 ? "uit" : $"{_delay} ms", _delay / 300f, text, muted);
        DrawHighlights(g, text, muted);
        DrawPicture(g, text, muted);
        DrawGallery(g, text, muted, accent);
        g.DrawString("Systeem", _section, text, Rx - 1, _autoRect.Y - 28);
        DrawToggle(g, _autoRect, "Met Windows starten, tonen bij beeld", _autoStart, text);
        DrawToggle(g, _awakeRect, "Scherm wakker houden", _keepAwake, text);
        using (var sep = new Pen(Theme.Border)) g.DrawLine(sep, ColW - Pad / 2, _videoSrcRect.Y - 28, ColW - Pad / 2, Height - Pad);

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
        using (var sep = new Pen(Theme.Border)) g.DrawLine(sep, Rx, ky - 10, W - Pad, ky - 10);
        (string k, string d)[] keys = [("F11", "volledig scherm"), ("M", "geluid"), ("S", "statusbalk"), ("Tab", "dit paneel"), ("1", "ware grootte"), ("R", "nog een keer"), ("B", "moment bewaren"), ("Esc", "terug")];
        float kx = Rx; float row = ky;
        foreach (var (k, d) in keys)
        {
            float kw = g.MeasureString(k, _kbd).Width + 8;
            float dw = g.MeasureString(d, _small).Width;
            if (kx + kw + dw + 4 > W - Pad) { kx = Rx; row += 26; }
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
                g.DrawString(m.ResolutionLabel, _small, muted, r.X + 104, ty + 1.5f);
                g.DrawString($"{m.Fps:0.##} fps", _body, text, r.X + 178, ty);
                g.DrawString(m.FormatName, _small, muted, r.X + 240, ty + 1.5f);
                if (m.Key == _activeKey && _selectedKey == "auto")
                    g.DrawString("actief", _small, accent, r.X + 288, ty + 1.5f);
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
        int hcl = ClipAt(e.Location);
        string? hp = PickerAt(e.Location);
        bool hi = _infoRect.Contains(e.Location), hf = _folderRect.Contains(e.Location), hres = _filters != new ImageFilters() && _resetRect.Contains(e.Location);
        if (row != _hoverRow || hc != _hoverClose || hr != _hoverReconnect || hu != _hoverUpdate
            || hcl != _hoverClip || hi != _hoverInfo || hf != _hoverFolder || hres != _hoverReset || hp != _hoverPick)
        {
            _hoverPick = hp;
            _hoverRow = row; _hoverClose = hc; _hoverReconnect = hr; _hoverUpdate = hu;
            _hoverClip = hcl; _hoverInfo = hi; _hoverFolder = hf; _hoverReset = hres;
            Invalidate();
        }
        bool clickable = row != -2 || hc || hr || hu || hcl >= 0 || hi || hf || hres || hp != null || _muteRect.Contains(e.Location)
            || _hlRect.Contains(e.Location) || _rangeRect.Contains(e.Location) || _autoRect.Contains(e.Location) || _awakeRect.Contains(e.Location) || SliderHit(e.Location) != null;
        Cursor = clickable ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoverRow = -2; _hoverClose = _hoverReconnect = _hoverFolder = _hoverReset = _hoverInfo = false; _hoverClip = -1; _hoverPick = null;
        Invalidate();
    }

    string? SliderHit(Point p)
    {
        var v = Rectangle.Inflate(new Rectangle(_volRect.X, _volRect.Y + 20, _volRect.Width, 20), 6, 4);
        var d = Rectangle.Inflate(new Rectangle(_delayRect.X, _delayRect.Y + 20, _delayRect.Width, 20), 6, 4);
        if (v.Contains(p)) return "vol";
        if (d.Contains(p)) return "delay";
        foreach (var (name, r) in new[] { ("sens", _sensRect), ("clips", _clipsRect), ("disk", _diskRect),
                     ("sharp", _sharpRect), ("bright", _brightRect), ("contrast", _contrastRect), ("sat", _satRect) })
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
        g.DrawString("Hoogtepunten", _section, text, Rx - 1, y);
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

    // ---------- beeld ----------

    public event Action<ImageFilters>? FiltersChanged;
    Rectangle _sharpRect, _brightRect, _contrastRect, _satRect, _rangeRect, _resetRect;
    ImageFilters _filters = new();
    bool _hoverReset;

    public void SetFilters(ImageFilters f)
    {
        if (_drag != null || f == _filters) return;
        _filters = f;
        Invalidate();
    }

    static string Signed(int v) => v == 0 ? "0" : v > 0 ? $"+{v}" : $"−{-v}";

    void DrawPicture(Graphics g, Brush text, Brush muted)
    {
        g.DrawString("Beeld", _section, text, Pad - 1, _sharpRect.Y - 28);
        if (_filters != new ImageFilters())
        {
            using var rb = new SolidBrush(_hoverReset ? Theme.Text : Theme.TextMuted);
            var rs = g.MeasureString("Standaard", _small);
            g.DrawString("Standaard", _small, rb, _resetRect.Right - rs.Width, _resetRect.Y + 3);
        }
        var f = _filters;
        DrawSlider(g, _sharpRect, "Scherpte", f.Sharpness == 0 ? "uit" : $"{f.Sharpness}%", f.Sharpness / 100f, text, muted);
        DrawSlider(g, _brightRect, "Helderheid", Signed(f.Brightness), (f.Brightness + 50) / 100f, text, muted);
        DrawSlider(g, _contrastRect, "Contrast", Signed(f.Contrast), (f.Contrast + 50) / 100f, text, muted);
        DrawSlider(g, _satRect, "Verzadiging", Signed(f.Saturation), (f.Saturation + 50) / 100f, text, muted);
        DrawToggle(g, _rangeRect, "Volledig kleurbereik (0–255)", f.FullRange, text);
    }

    // ---------- clips ----------

    public sealed record ClipItem(string Path, string Label, string Detail);
    public event Action<ClipItem>? ClipClicked;
    public event Action? FolderClicked;
    const int ClipRows = 4, ClipRowH = 32;
    Rectangle _galleryRect, _folderRect;
    IReadOnlyList<ClipItem> _clipItems = [];
    int _clipScroll, _hoverClip = -1;
    bool _hoverFolder;

    public void SetClips(IReadOnlyList<ClipItem> clips)
    {
        _clipItems = clips;
        _clipScroll = Math.Clamp(_clipScroll, 0, Math.Max(0, clips.Count - ClipRows));
        Invalidate();
    }

    int ClipAt(Point p)
    {
        if (!_galleryRect.Contains(p)) return -1;
        int i = (p.Y - _galleryRect.Y) / ClipRowH + _clipScroll;
        return i < _clipItems.Count ? i : -1;
    }

    void DrawGallery(Graphics g, Brush text, Brush muted, Brush accent)
    {
        g.DrawString("Clips", _section, text, Rx - 1, _galleryRect.Y - 28);
        using (var fb = new SolidBrush(_hoverFolder ? Theme.Text : Theme.TextMuted))
        {
            var fs = g.MeasureString("Map openen", _small);
            g.DrawString("Map openen", _small, fb, _folderRect.Right - fs.Width, _folderRect.Y + 3);
        }
        if (_clipItems.Count == 0)
        {
            g.DrawString("Nog geen clips. Druk op B om een moment te bewaren.", _small, muted, Rx, _galleryRect.Y + 8);
            return;
        }
        for (int i = 0; i < ClipRows; i++)
        {
            int idx = i + _clipScroll;
            if (idx >= _clipItems.Count) break;
            var c = _clipItems[idx];
            var r = new Rectangle(_galleryRect.X, _galleryRect.Y + i * ClipRowH, _galleryRect.Width, ClipRowH - 2);
            bool hover = idx == _hoverClip;
            if (hover)
            {
                using var p = Theme.RoundRect(r, 6);
                using var b = new SolidBrush(Theme.SurfaceHover);
                g.FillPath(b, p);
            }
            float ty = r.Y + (r.Height - 18) / 2f;
            g.DrawString(Theme.IconPlay, _icon, hover ? accent : muted, r.X + 8, r.Y + (r.Height - 14) / 2f);
            g.DrawString(c.Label, _body, text, r.X + 32, ty);
            var ds = g.MeasureString(c.Detail, _small);
            g.DrawString(c.Detail, _small, muted, r.Right - 10 - ds.Width, ty + 1.5f);
        }
        if (_clipItems.Count > ClipRows)
        {
            float h = Math.Max(16, _galleryRect.Height * (float)ClipRows / _clipItems.Count);
            float t = _galleryRect.Y + (_galleryRect.Height - h) * _clipScroll / Math.Max(1, _clipItems.Count - ClipRows);
            using var b = new SolidBrush(Theme.Border);
            using var p = Theme.RoundRect(new RectangleF(_galleryRect.Right + 2, t, 3, h), 1.5f);
            g.FillPath(b, p);
        }
    }

    // ---------- kaartdetails ----------

    Rectangle _infoRect;
    bool _hoverInfo;
    CardInfoForm? _info;

    void ShowCardInfo()
    {
        _info ??= new CardInfoForm();
        _info.SetData(_device, _modes, _activeKey);
        if (!_info.Visible)
        {
            var wa = Screen.FromControl(this).WorkingArea;
            int x = Right + 8 + _info.Width <= wa.Right ? Right + 8 : Math.Max(wa.Left, Left - 8 - _info.Width);
            _info.Location = new Point(x, Math.Clamp(Top, wa.Top, Math.Max(wa.Top, wa.Bottom - _info.Height)));
            _info.Show(this);
        }
        else _info.Activate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) _info?.Hide();
    }

    // ---------- bronnen (video, geluid in/uit) ----------

    /// <summary>Gekozen bron of "" (automatisch); Windows-naam als waarde.</summary>
    public event Action<string>? VideoDeviceSelected;
    public event Action<string>? AudioInputSelected;
    public event Action<string>? AudioOutputSelected;
    public Func<List<string>>? ListVideoDevices, ListAudioInputs, ListAudioOutputs;

    string _videoSetting = "", _audioInSetting = "", _audioInActive = "", _audioOutSetting = "", _audioOutActive = "";
    string? _hoverPick;
    ContextMenuStrip? _menu;

    /// <summary>Wat er gekozen is (leeg = automatisch) en wat er nu echt gebruikt wordt.</summary>
    public void SetSources(string videoSetting, string audioInSetting, string audioInActive, string audioOutSetting, string audioOutActive)
    {
        if (_videoSetting == videoSetting && _audioInSetting == audioInSetting && _audioInActive == audioInActive
            && _audioOutSetting == audioOutSetting && _audioOutActive == audioOutActive) return;
        _videoSetting = videoSetting; _audioInSetting = audioInSetting; _audioInActive = audioInActive;
        _audioOutSetting = audioOutSetting; _audioOutActive = audioOutActive;
        Invalidate();
    }

    /// <summary>Tekst in de keuzeregel: wat er gekozen is, en wat er werkelijk gebruikt wordt als dat afwijkt.</summary>
    static string PickerValue(string setting, string active, string autoLabel)
    {
        if (setting.Length == 0) return string.IsNullOrEmpty(active) ? autoLabel : $"{autoLabel} · {active}";
        if (string.IsNullOrEmpty(active) || active.Contains(setting, StringComparison.OrdinalIgnoreCase)) return string.IsNullOrEmpty(active) ? setting : active;
        return $"{setting} niet gevonden · {active}";
    }

    string? PickerAt(Point p) =>
        _videoSrcRect.Contains(p) ? "video" : _audioInRect.Contains(p) ? "in" : _audioOutRect.Contains(p) ? "out" : null;

    void DrawPicker(Graphics g, Rectangle r, string label, string value, bool hover, Brush text, Brush muted)
    {
        if (hover)
        {
            using var p = Theme.RoundRect(r, 6);
            using var b = new SolidBrush(Theme.SurfaceHover);
            g.FillPath(b, p);
        }
        float ty = r.Y + (r.Height - 18) / 2f;
        g.DrawString(label, _body, text, r.X + 6, ty);
        float lw = g.MeasureString(label, _body).Width + 16;
        var chevron = new RectangleF(r.Right - 24, r.Y + (r.Height - 14) / 2f, 18, 16);
        g.DrawString(Theme.IconChevronDown, _icon, hover ? text : muted, chevron.X, chevron.Y);
        var vr = new RectangleF(r.X + 6 + lw, ty + 1.5f, chevron.X - 6 - (r.X + 6 + lw), 18);
        using var fmt = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter };
        g.DrawString(value, _small, muted, vr, fmt);
    }

    void ShowPickerMenu(string which)
    {
        _menu?.Dispose();
        _menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true, Font = _small };
        var (list, setting, autoLabel, pick) = which switch
        {
            "video" => (ListVideoDevices, _videoSetting, "Automatisch (capture-kaart zoeken)", (Action<string>)(v => VideoDeviceSelected?.Invoke(v))),
            "in" => (ListAudioInputs, _audioInSetting, "Automatisch (capture-kaart zoeken)", v => AudioInputSelected?.Invoke(v)),
            _ => (ListAudioOutputs, _audioOutSetting, "Standaardapparaat van Windows", (Action<string>)(v => AudioOutputSelected?.Invoke(v))),
        };
        List<string> names;
        try { names = list?.Invoke() ?? []; } catch { names = []; }

        void Add(string label, string value, bool check, bool enabled = true)
        {
            var item = new ToolStripMenuItem(label) { Checked = check, Enabled = enabled, ForeColor = Theme.Text };
            item.Click += (_, _) => { pick(value); Invalidate(); };
            _menu!.Items.Add(item);
        }

        Add(autoLabel, "", setting.Length == 0);
        _menu.Items.Add(new ToolStripSeparator());
        bool exact = names.Any(n => string.Equals(n, setting, StringComparison.OrdinalIgnoreCase));
        foreach (var n in names)
        {
            bool check = setting.Length > 0 && (exact
                ? string.Equals(n, setting, StringComparison.OrdinalIgnoreCase)
                : n.Contains(setting, StringComparison.OrdinalIgnoreCase));
            Add(n, n, check);
            if (check && !exact) exact = true; // maar één vinkje
        }
        if (setting.Length > 0 && !names.Any(n => n.Contains(setting, StringComparison.OrdinalIgnoreCase)))
            Add($"{setting}  (niet aangesloten)", setting, true);
        if (names.Count == 0)
            _menu.Items.Add(new ToolStripMenuItem("Geen apparaten gevonden") { Enabled = false });

        if (which != "video")
        {
            _menu.Items.Add(new ToolStripSeparator());
            var sys = new ToolStripMenuItem("Geluidsinstellingen van Windows…") { ForeColor = Theme.TextMuted };
            string tab = which == "in" ? "1" : "0";
            sys.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("control.exe", $"mmsys.cpl,,{tab}") { UseShellExecute = true }); }
                catch { }
            };
            _menu.Items.Add(sys);
        }

        var r = which == "video" ? _videoSrcRect : which == "in" ? _audioInRect : _audioOutRect;
        _menu.MinimumSize = new Size(r.Width, 0);
        _menu.Show(this, new Point(r.X, r.Bottom + 2));
    }

    /// <summary>Donker keuzemenu in de stijl van het paneel.</summary>
    sealed class DarkMenuRenderer() : ToolStripProfessionalRenderer(new DarkColors())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? e.Item.ForeColor : Theme.TextFaint;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            using var f = Theme.IconFont(12f);
            using var b = new SolidBrush(Theme.Accent);
            var r = e.ImageRectangle;
            e.Graphics.DrawString(Theme.IconCheck, f, b, r.X + 1, r.Y + (r.Height - 12) / 2f);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Theme.Border);
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 4, y, e.Item.Width - 4, y);
        }
    }

    sealed class DarkColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Background;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Theme.SurfaceHover;
        public override Color MenuItemSelected => Theme.SurfaceHover;
        public override Color CheckBackground => Theme.Background;
        public override Color CheckSelectedBackground => Theme.SurfaceHover;
        public override Color CheckPressedBackground => Theme.SurfaceHover;
        public override Color ImageMarginGradientBegin => Theme.Background;
        public override Color ImageMarginGradientMiddle => Theme.Background;
        public override Color ImageMarginGradientEnd => Theme.Background;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
    }

    // ---------- opstarten ----------

    public event Action<bool>? AutoStartToggled;
    Rectangle _autoRect;
    bool _autoStart;

    public void SetAutoStart(bool on)
    {
        if (_autoStart == on) return;
        _autoStart = on;
        Invalidate();
    }

    public event Action<bool>? KeepAwakeToggled;
    Rectangle _awakeRect;
    bool _keepAwake;

    public void SetKeepAwake(bool on)
    {
        if (_keepAwake == on) return;
        _keepAwake = on;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_closeRect.Contains(e.Location)) { Hide(); return; }
        if (_folderRect.Contains(e.Location)) { FolderClicked?.Invoke(); return; }
        if (_infoRect.Contains(e.Location)) { ShowCardInfo(); return; }
        var pick = PickerAt(e.Location);
        if (pick != null) { ShowPickerMenu(pick); return; }
        if (_filters != new ImageFilters() && _resetRect.Contains(e.Location)) { _filters = new(); FiltersChanged?.Invoke(_filters); Invalidate(); return; }
        if (_rangeRect.Contains(e.Location)) { _filters = _filters with { FullRange = !_filters.FullRange }; FiltersChanged?.Invoke(_filters); Invalidate(); return; }
        if (_autoRect.Contains(e.Location)) { _autoStart = !_autoStart; AutoStartToggled?.Invoke(_autoStart); Invalidate(); return; }
        if (_awakeRect.Contains(e.Location)) { _keepAwake = !_keepAwake; KeepAwakeToggled?.Invoke(_keepAwake); Invalidate(); return; }
        int clip = ClipAt(e.Location);
        if (clip >= 0) { ClipClicked?.Invoke(_clipItems[clip]); return; }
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
        var r = _drag switch
        {
            "vol" => _volRect, "sens" => _sensRect, "clips" => _clipsRect, "disk" => _diskRect,
            "sharp" => _sharpRect, "bright" => _brightRect, "contrast" => _contrastRect, "sat" => _satRect, _ => _delayRect,
        };
        float f = Math.Clamp((x - r.X) / (float)r.Width, 0f, 1f);
        int signed = (int)Math.Round(f * 100) - 50;
        if (_drag is "sharp" or "bright" or "contrast" or "sat")
        {
            var nf = _drag switch
            {
                "sharp" => _filters with { Sharpness = (int)Math.Round(f * 20) * 5 },
                "bright" => _filters with { Brightness = signed },
                "contrast" => _filters with { Contrast = signed },
                _ => _filters with { Saturation = signed },
            };
            if (nf != _filters) { _filters = nf; FiltersChanged?.Invoke(nf); }
        }
        else if (_drag == "vol") { _volume = f; VolumeChanged?.Invoke(f); }
        else if (_drag == "sens") _sens = 1 + (int)Math.Round(f * 9);
        else if (_drag == "clips") _maxClips = 5 + (int)Math.Round(f * 45);
        else if (_drag == "disk") _diskMb = DiskSteps[(int)Math.Round(f * (DiskSteps.Length - 1))];
        else { _delay = (int)Math.Round(f * 300 / 5) * 5; }
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_galleryRect.Contains(e.Location))
        {
            _clipScroll = Math.Clamp(_clipScroll - Math.Sign(e.Delta), 0, Math.Max(0, _clipItems.Count - ClipRows));
            _hoverClip = ClipAt(e.Location);
            Invalidate();
            return;
        }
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
        if (disposing) { _menu?.Dispose(); _title.Dispose(); _section.Dispose(); _body.Dispose(); _small.Dispose(); _icon.Dispose(); _kbd.Dispose(); }
        base.Dispose(disposing);
    }
}
