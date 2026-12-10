using System.Runtime.InteropServices;

namespace CaptureView;

/// <summary>
/// Het hoofdvenster: alleen het capture-beeld, zonder randen. Dit venster deel je in Discord.
/// Statusbalk en instellingen zijn aparte vensters, zodat je vrienden die niet zien.
/// </summary>
sealed class MainForm : Form
{
    readonly AppSettings _settings;
    VideoRenderer? _renderer;
    VideoCapture? _capture;
    AudioPassthrough? _audio;
    ReplayBuffer? _ring;
    ReplayPlayer? _replay;
    ClipPlayer? _clips;
    NotifyIcon? _tray;
    bool _trayWaiting;
    DateTime _signalSince = DateTime.MaxValue;
    HighlightManager? _highlights;
    GameSession _session = new();
    readonly SessionTracker _tracker;
    bool _cardShownForSession;
    readonly ToastWindow _toast = new();
    readonly StatusOverlay _overlay = new();
    readonly SettingsPanel _panel = new();
    readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 250 };
    readonly Updater _updater = new();
    IReadOnlyList<VideoMode> _modes = [];
    string _deviceName = "";
    bool _fullscreen;
    Rectangle _windowedBounds;
    DateTime _lastMouseMove = DateTime.Now;
    bool _cursorHidden;
    Point _lastMousePos;

    public MainForm(AppSettings settings, bool startInTray = false)
    {
        _settings = settings;
        _trayWaiting = startInTray;
        if (startInTray || settings.StartWithWindows) CreateTray();
        _tracker = new SessionTracker(_session);
        Text = "CaptureView";
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.Black;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        MinimumSize = new Size(320, 180);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque | ControlStyles.UserPaint, true);

        var wa = Screen.PrimaryScreen!.WorkingArea;
        var size = new Size(Math.Clamp(settings.WindowWidth, 320, wa.Width), Math.Clamp(settings.WindowHeight, 180, wa.Height));
        var loc = settings.WindowX == int.MinValue
            ? new Point(wa.X + (wa.Width - size.Width) / 2, wa.Y + (wa.Height - size.Height) / 2)
            : new Point(settings.WindowX, settings.WindowY);
        var bounds = new Rectangle(loc, size);
        if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(bounds)))
            bounds.Location = new Point(wa.X + (wa.Width - size.Width) / 2, wa.Y + (wa.Height - size.Height) / 2);
        Bounds = bounds;

        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        _panel.ModeSelected += key =>
        {
            _settings.VideoMode = key;
            _settings.Save();
            _capture?.SetMode(key);
        };
        _panel.MuteChanged += m => SetMuted(m);
        _panel.VolumeChanged += v => { if (_audio != null) _audio.Volume = v; _settings.Volume = v; };
        _panel.DelayChanged += d => { if (_audio != null) _audio.DelayMs = d; _settings.AudioDelayMs = d; _settings.Save(); };
        _panel.ListVideoDevices = VideoCapture.ListDevices;
        _panel.ListAudioInputs = AudioPassthrough.ListInputs;
        _panel.ListAudioOutputs = AudioPassthrough.ListOutputs;
        _panel.VideoDeviceSelected += name =>
        {
            _settings.VideoDevice = name;
            _settings.Save();
            _capture?.Reconnect();
            UpdateUi();
        };
        _panel.AudioInputSelected += name =>
        {
            _settings.AudioDevice = name;
            _settings.Save();
            _audio?.Restart();
            UpdateUi();
        };
        _panel.AudioOutputSelected += name =>
        {
            _settings.AudioOutputDevice = name;
            _settings.Save();
            _audio?.Restart();
            UpdateUi();
        };
        _panel.ReconnectClicked += () => { _capture?.Reconnect(); _audio?.Restart(); };
        _panel.UpdateClicked += () => _ = InstallUpdate();
        _panel.HighlightsToggled += on => { _settings.HighlightsEnabled = on; _settings.Save(); UpdateUi(); };
        _panel.HighlightLimitsChanged += (sens, clips, mb) =>
        {
            _settings.HighlightSensitivity = sens; _settings.HighlightMaxClips = clips; _settings.HighlightMaxDiskMB = mb;
            _settings.Save();
        };
        _panel.FiltersChanged += f =>
        {
            _settings.Sharpness = f.Sharpness; _settings.Brightness = f.Brightness; _settings.Contrast = f.Contrast;
            _settings.Saturation = f.Saturation; _settings.FullRange = f.FullRange;
            _renderer?.SetFilters(f);
        };
        _panel.ClipClicked += c =>
        {
            if (_clips == null || !File.Exists(c.Path)) { RefreshClips(); return; }
            _panel.Hide();
            Activate();
            _replay?.Cancel();
            _clips.Play(c.Path, c.Label);
            Toast("Clip terugkijken", "Spatie pauze  ·  ← → 5 s  ·  ↑ ↓ snelheid  ·  Esc live");
        };
        _panel.FolderClicked += () =>
        {
            try
            {
                Directory.CreateDirectory(GameSession.Root);
                System.Diagnostics.Process.Start("explorer.exe", $"\"{GameSession.Root}\"");
            }
            catch (Exception ex) { Log.Write("Map openen: " + ex.Message); }
        };
        _panel.KeepAwakeToggled += on =>
        {
            _settings.KeepScreenAwake = on;
            _settings.Save();
            UpdateAwake();
        };
        _panel.AutoStartToggled += on =>
        {
            _settings.StartWithWindows = on;
            _settings.Save();
            AutoStart.Apply(on);
        };
        _panel.VisibleChanged += (_, _) => { if (_panel.Visible) RefreshClips(); };
        _updater.Changed += () => BeginInvokeSafe(() =>
        {
            UpdateUi();
            if (_updater.Available != null && !_overlay.Visible && Visible) ShowOverlay(); // eenmalig zichtbaar maken
        });
        _panel.KeyDown +=(_, e) => { if (HandleKey(e.KeyData)) e.Handled = true; };
        _panel.VisibleChanged += (_, _) => { if (!_panel.Visible) _settings.Save(); };
        _overlay.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) ToggleSettings(); };

        _uiTimer.Tick += (_, _) => UpdateUi();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x00020000 /*WS_MINIMIZEBOX*/ | 0x00080000 /*WS_SYSMENU*/;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(Handle, rounded: false);
    }

    protected override void SetVisibleCore(bool value)
    {
        // Met Windows gestart: onzichtbaar beginnen, de kaart wel al openen. Verschijnen zodra er beeld is.
        if (_trayWaiting && value)
        {
            if (!IsHandleCreated) { CreateHandle(); Start(); }
            value = false;
        }
        base.SetVisibleCore(value);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_renderer == null) Start();
    }

    void Start()
    {
        _renderer = new VideoRenderer(Handle, ClientSize.Width, ClientSize.Height);
        Log.Write($"Renderer on {Handle}, adapter {_renderer.AdapterName}");

        _capture = new VideoCapture(_renderer, () => _settings.VideoDevice, _settings.VideoMode);
        _capture.ModesChanged += (dev, modes) => BeginInvokeSafe(() =>
        {
            _deviceName = dev;
            _modes = modes;
            _panel.SetModes(dev, modes);
        });
        _capture.StatusChanged += _ => BeginInvokeSafe(UpdateUi);

        _audio = new AudioPassthrough(() => _settings.AudioDevice, () => _settings.AudioOutputDevice, _settings.Volume, _settings.Muted, _settings.AudioDelayMs);
        _audio.StatusChanged += () => BeginInvokeSafe(UpdateUi);
        _clips = new ClipPlayer(_renderer, _audio);
        _clips.Failed += reason => BeginInvokeSafe(() => Toast("Clip afspelen lukte niet", reason, warn: true));
        var filters = ImageFilters.From(_settings);
        _renderer.SetFilters(filters);
        _panel.SetFilters(filters);
        _panel.SetAutoStart(_settings.StartWithWindows);
        _panel.SetKeepAwake(_settings.KeepScreenAwake);
        if (_settings.StartWithWindows) AutoStart.Apply(true); // pad bijwerken na verplaatsen

        if (_settings.ReplayEnabled)
        {
            _ring = new ReplayBuffer(Math.Max(20, _settings.ReplaySeconds + 6));
            _renderer.EnableReplay(_ring);
            _audio.Ring = _ring;
            _replay = new ReplayPlayer(_renderer, _ring, _audio)
            {
                Seconds = Math.Clamp(_settings.ReplaySeconds, 3, 14),
                Speed = Math.Clamp(_settings.ReplaySpeed, 0.25, 1),
            };
            _highlights = new HighlightManager(_ring, _settings, _session);
            _audio.SampleTap += _highlights.OnAudio;
            _highlights.Saved += m => BeginInvokeSafe(() =>
                Toast("Moment bewaard", $"{(m.Manual ? "handmatig" : "automatisch")}  ·  {m.Wall:HH:mm:ss}"));
            _highlights.Skipped += reason => BeginInvokeSafe(() => Toast("Moment niet bewaard", reason, warn: true));
            _highlights.Marked += m => _tracker.RequestThumbnail(m);
        }
        _capture.FrameTap += _tracker.OnFrame;
        if (_settings.GlobalHotkeys) RegisterHotkeys();

        _overlay.Owner = this;
        _panel.Owner = this;
        if (_settings.Fullscreen) SetFullscreen(true);
        UpdateUi();
        if (_settings.StatusBarVisible && !_trayWaiting) ShowOverlay();
        _uiTimer.Start();
        if (_settings.CheckForUpdates) _ = Task.Run(async () => { await Task.Delay(3000); await _updater.CheckAsync(); });
    }

    async Task InstallUpdate()
    {
        if (_updater.Available == null || _updater.Busy) return;
        if (await _updater.InstallAsync()) Close();
    }

    void BeginInvokeSafe(Action a)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(a); } catch (InvalidOperationException) { }
    }

    // ---------- status ----------

    (string label, Color dot, bool pulse) VideoState()
    {
        var st = _capture?.Status;
        if (st == null) return ("Starten…", Theme.TextFaint, false);
        switch (st.State)
        {
            case CaptureState.Live:
            case CaptureState.Connecting when st.Mode != null:
                var since = _capture!.SinceLastFrame;
                if (since.TotalMilliseconds < 1000) return ("Live", Theme.Accent, true);
                return since == TimeSpan.MaxValue ? ("Wachten op beeld…", Theme.Warn, false) : ("Geen signaal", Theme.Warn, false);
            case CaptureState.Busy: return ("Kaart bezet", Theme.Warn, false);
            case CaptureState.Error: return ("Opnieuw verbinden…", Theme.Warn, false);
            case CaptureState.Connecting: return ("Verbinden…", Theme.Warn, false);
            default: return (st.Message.Length > 0 ? st.Message : "Zoeken…", Theme.TextFaint, false);
        }
    }

    void UpdateUi()
    {
        if (_capture == null || _audio == null) return;
        CheckSessionEnd();
        UpdateAwake();
        CheckTrayReveal();
        var (label, dot, pulse) = VideoState();
        var st = _capture.Status;
        var items = new List<StatusOverlay.Item> { new(label, pulse ? Theme.Text : Theme.TextMuted) };
        if (st.Mode != null && (st.State == CaptureState.Live || st.State == CaptureState.Connecting))
        {
            items.Add(new($"{st.Mode.Width} × {st.Mode.Height}", Theme.Text));
            double fps = _capture.MeasuredFps;
            items.Add(new(fps > 0 ? $"{fps:0} fps" : $"{st.Mode.Fps:0.##} fps", Theme.Text));
            items.Add(new(st.Mode.FormatName, Theme.TextMuted));
        }
        else if (st.State is CaptureState.Busy or CaptureState.Error && st.Message.Length > 0)
        {
            items.Add(new(st.Message, Theme.TextMuted));
        }

        if (!_audio.IsRunning)
            items.Add(new(_audio.Status, Theme.Warn));
        else if (_audio.Muted)
        {
            items.Add(new(Theme.IconMute, Theme.Warn, Icon: true));
            items.Add(new("Geluid uit", Theme.Warn, Joined: true));
        }
        else
            items.Add(new(Theme.IconVolume, Theme.TextMuted, Icon: true));
        if (_updater.State.Length > 0)
            items.Add(new(_updater.State, _updater.Busy ? Theme.Accent : Theme.Warn));
        else if (_updater.Available != null)
            items.Add(new($"Update {_updater.Available.ToString(3)}  ·  U", Theme.Accent));
        items.Add(new("Tab  instellingen", Theme.TextFaint));
        _overlay.SetContent(dot, pulse, items.ToArray());
        PositionOverlay();

        string activeKey = st.Mode?.Key ?? "";
        _panel.SetState(_settings.VideoMode, activeKey, label, _audio.IsRunning ? (_audio.DeviceName ?? "") : _audio.Status,
            _audio.Muted, _audio.Volume, _audio.DelayMs);
        _panel.SetSources(_settings.VideoDevice, _settings.AudioDevice, _audio.IsRunning ? (_audio.DeviceName ?? "") : "",
            _settings.AudioOutputDevice, _audio.IsRunning ? (_audio.OutputName ?? "") : "");
        int saved;
        lock (_session.Moments) saved = _session.Moments.Count(m => m.ClipPath != null);
        _panel.SetHighlights(_settings.HighlightsEnabled, _settings.HighlightSensitivity, _settings.HighlightMaxClips,
            _settings.HighlightMaxDiskMB, _highlights == null ? "uit" : saved == 0 ? "" : saved == 1 ? "1 bewaard" : $"{saved} bewaard");
        if (_updater.Busy) _panel.SetUpdate(_updater.State, false);
        else if (_updater.Available != null) _panel.SetUpdate($"Bijwerken naar {_updater.Available.ToString(3)}", true);
        else _panel.SetUpdate(_updater.State.Length > 0 ? _updater.State : $"Versie {Updater.Current.ToString(3)}", false);

        // Cursor verbergen in volledig scherm als de muis stilstaat
        if (_fullscreen && !_cursorHidden && (DateTime.Now - _lastMouseMove).TotalSeconds > 2 && !_panel.Visible
            && ClientRectangle.Contains(PointToClient(MousePosition)))
        {
            Cursor.Hide();
            _cursorHidden = true;
        }
    }

    void ShowOverlay()
    {
        PositionOverlay();
        if (!_overlay.Visible) _overlay.Show(this);
    }

    void PositionOverlay()
    {
        if (!IsHandleCreated) return;
        var origin = PointToScreen(Point.Empty);
        _overlay.Location = new Point(origin.X + 14, origin.Y + ClientSize.Height - _overlay.Height - 14);
        _toast.Reposition();
    }

    // ---------- toetsen ----------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (HandleKey(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    bool HandleKey(Keys key)
    {
        // Clip terugkijken: bediening zoals de LivePlay-speler. Alleen zolang er een clip speelt;
        // daarbuiten doen deze toetsen niets en blijft het scherm puur gameplay.
        if (_clips?.Active == true)
        {
            switch (key)
            {
                case Keys.Space: _clips.TogglePause(); return true;
                case Keys.Left: _clips.SeekBy(-5); return true;
                case Keys.Right: _clips.SeekBy(5); return true;
                case Keys.Up:
                case Keys.Down: _clips.ToggleSpeed(); return true;
            }
        }
        switch (key)
        {
            case Keys.F11:
            case Keys.F:
            case Keys.Enter:
            case Keys.Alt | Keys.Enter:
                SetFullscreen(!_fullscreen); return true;
            case Keys.Escape:
                if (_clips?.Active == true) { _clips.Cancel(); return true; }
                if (_panel.Visible) _panel.Hide();
                else if (_fullscreen) SetFullscreen(false);
                return true;
            case Keys.M:
                SetMuted(!(_audio?.Muted ?? false)); return true;
            case Keys.S:
            case Keys.F1:
                ToggleStatusBar(); return true;
            case Keys.Tab:
            case Keys.I:
                ToggleSettings(); return true;
            case Keys.D1:
            case Keys.NumPad1:
                NativeSize(); return true;
            case Keys.Control | Keys.R:
                _capture?.Reconnect(); _audio?.Restart(); return true;
            case Keys.U:
                _ = InstallUpdate(); return true;
            case Keys.R:
                if (_clips?.Active == true) { _clips.Cancel(); return true; }
                _replay?.Toggle(); return true;
            case Keys.B:
                _highlights?.MarkNow(); return true;
            case Keys.Control | Keys.W:
            case Keys.Control | Keys.Q:
                Close(); return true;
        }
        return false;
    }

    void SetMuted(bool muted)
    {
        if (_audio != null) _audio.Muted = muted;
        _settings.Muted = muted;
        _settings.Save();
        UpdateUi();
    }

    void ToggleStatusBar()
    {
        _settings.StatusBarVisible = !_settings.StatusBarVisible;
        if (_settings.StatusBarVisible) ShowOverlay(); else _overlay.Hide();
        _settings.Save();
    }

    void ToggleSettings()
    {
        if (_panel.Visible) { _panel.Hide(); return; }
        var origin = PointToScreen(Point.Empty);
        var screen = Screen.FromControl(this).WorkingArea;
        int x = origin.X + (ClientSize.Width - _panel.Width) / 2;
        int y = origin.Y + (ClientSize.Height - _panel.Height) / 2;
        x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - _panel.Width));
        y = Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - _panel.Height));
        _panel.Location = new Point(x, y);
        RestoreCursor();
        _panel.Show(this);
        _panel.Activate();
    }

    void NativeSize()
    {
        var mode = _capture?.Status.Mode;
        if (mode == null) return;
        if (_fullscreen) SetFullscreen(false);
        var wa = Screen.FromControl(this).WorkingArea;
        double scale = Math.Min(1.0, Math.Min((double)wa.Width / mode.Width, (double)wa.Height / mode.Height));
        var size = new Size((int)(mode.Width * scale), (int)(mode.Height * scale));
        Bounds = new Rectangle(wa.X + (wa.Width - size.Width) / 2, wa.Y + (wa.Height - size.Height) / 2, size.Width, size.Height);
    }

    void SetFullscreen(bool on)
    {
        if (on == _fullscreen) return;
        if (on)
        {
            _windowedBounds = Bounds;
            _fullscreen = true;
            Bounds = Screen.FromControl(this).Bounds;
        }
        else
        {
            _fullscreen = false;
            Bounds = _windowedBounds.IsEmpty ? new Rectangle(100, 100, 1280, 720) : _windowedBounds;
            RestoreCursor();
        }
        _settings.Fullscreen = on;
        _settings.Save();
        PositionOverlay();
    }

    void RestoreCursor()
    {
        if (_cursorHidden) { Cursor.Show(); _cursorHidden = false; }
    }

    // ---------- muis en venster ----------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Location == _lastMousePos) return;
        _lastMousePos = e.Location;
        _lastMouseMove = DateTime.Now;
        RestoreCursor();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left) SetFullscreen(!_fullscreen);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Right) ToggleSettings();
    }

    // ---------- globale sneltoetsen ----------

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    const int WM_HOTKEY = 0x312, HotkeyReplay = 1, HotkeyMark = 2;
    const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;

    void RegisterHotkeys()
    {
        if (_replay != null && !RegisterHotKey(Handle, HotkeyReplay, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.R))
            Log.Write("Ctrl+Alt+R is al in gebruik door een ander programma");
        if (_highlights != null && !RegisterHotKey(Handle, HotkeyMark, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.B))
            Log.Write("Ctrl+Alt+B is al in gebruik door een ander programma");
    }

    void OnHotkey(int id)
    {
        if (id == HotkeyReplay) _replay?.Toggle();
        else if (id == HotkeyMark) _highlights?.MarkNow();
    }

    void Toast(string text, string detail, bool warn = false)
    {
        if (!IsHandleCreated || WindowState == FormWindowState.Minimized || !Visible) return;
        _toast.Pop(this, () => RectangleToScreen(ClientRectangle), text, detail, warn);
    }

    const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDBLCLK = 0xA3, WM_NCRBUTTONUP = 0xA5, WM_NCRBUTTONDOWN = 0xA4,
              WM_SIZING = 0x214, WM_ERASEBKGND = 0x14, WM_NCMOUSEMOVE = 0xA0, WM_CONTEXTMENU = 0x7B;
    const int HTCLIENT = 1, HTCAPTION = 2, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14,
              HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_ERASEBKGND:
                m.Result = 1;
                return;
            case WM_HOTKEY:
                OnHotkey(m.WParam.ToInt32());
                return;
            case WM_NCHITTEST:
                if (_fullscreen) { m.Result = HTCLIENT; return; }
                m.Result = HitTest(new Point((short)(m.LParam.ToInt64() & 0xffff), (short)(m.LParam.ToInt64() >> 16 & 0xffff)));
                return;
            case WM_NCLBUTTONDBLCLK:
                SetFullscreen(!_fullscreen);
                return;
            case WM_NCRBUTTONDOWN:
                return;
            case WM_NCRBUTTONUP:
            case WM_CONTEXTMENU:
                ToggleSettings();
                return;
            case WM_NCMOUSEMOVE:
                _lastMouseMove = DateTime.Now;
                RestoreCursor();
                break;
            case WM_SIZING:
                KeepAspect(m.WParam.ToInt32(), m.LParam);
                m.Result = 1;
                return;
        }
        base.WndProc(ref m);
    }

    nint HitTest(Point screen)
    {
        var p = PointToClient(screen);
        int edge = 8;
        bool l = p.X < edge, r = p.X >= ClientSize.Width - edge, t = p.Y < edge, b = p.Y >= ClientSize.Height - edge;
        if (t && l) return HTTOPLEFT;
        if (t && r) return HTTOPRIGHT;
        if (b && l) return HTBOTTOMLEFT;
        if (b && r) return HTBOTTOMRIGHT;
        if (l) return HTLEFT;
        if (r) return HTRIGHT;
        if (t) return HTTOP;
        if (b) return HTBOTTOM;
        return HTCAPTION; // overal slepen
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>Venster houdt de beeldverhouding van de video aan, zodat Discord geen zwarte randen streamt.</summary>
    void KeepAspect(int edge, IntPtr lParam)
    {
        var mode = _capture?.Status.Mode;
        double aspect = mode != null && mode.Height > 0 ? (double)mode.Width / mode.Height : 16.0 / 9.0;
        var rc = Marshal.PtrToStructure<RECT>(lParam);
        int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
        const int LEFT = 1, RIGHT = 2, TOP = 3, TOPLEFT = 4, TOPRIGHT = 5, BOTTOM = 6, BOTTOMLEFT = 7, BOTTOMRIGHT = 8;
        if (edge is LEFT or RIGHT)
        {
            rc.Bottom = rc.Top + (int)Math.Round(w / aspect);
        }
        else if (edge is TOP or BOTTOM)
        {
            int nw = (int)Math.Round(h * aspect);
            rc.Right = rc.Left + nw;
        }
        else
        {
            int nh = (int)Math.Round(w / aspect);
            if (edge is TOPLEFT or TOPRIGHT) rc.Top = rc.Bottom - nh; else rc.Bottom = rc.Top + nh;
        }
        _ = BOTTOMLEFT; _ = BOTTOMRIGHT;
        Marshal.StructureToPtr(rc, lParam, false);
    }

    protected override void OnPaint(PaintEventArgs e) => _renderer?.Redraw();

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized) return;
        _renderer?.Resize(ClientSize.Width, ClientSize.Height);
        PositionOverlay();
    }

    protected override void OnMove(EventArgs e)
    {
        base.OnMove(e);
        PositionOverlay();
    }

    bool _awake;

    /// <summary>Alleen wakker houden bij live beeld in een zichtbaar venster; zonder signaal mag het scherm gewoon uit.</summary>
    void SetAwake(bool on)
    {
        if (on == _awake) return;
        _awake = on;
        KeepAwake.Apply(on);
    }

    void UpdateAwake()
    {
        var since = _capture?.SinceLastFrame ?? TimeSpan.MaxValue;
        SetAwake(_settings.KeepScreenAwake && Visible && since < TimeSpan.FromMinutes(2));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _uiTimer.Stop();
        var b = _fullscreen ? _windowedBounds : (WindowState == FormWindowState.Normal ? Bounds : RestoreBounds);
        if (!b.IsEmpty)
        {
            _settings.WindowX = b.X; _settings.WindowY = b.Y;
            _settings.WindowWidth = b.Width; _settings.WindowHeight = b.Height;
        }
        _settings.Save();
        RestoreCursor();
        SetAwake(false);
        UnregisterHotKey(Handle, HotkeyReplay);
        UnregisterHotKey(Handle, HotkeyMark);
        _clips?.Cancel();
        _tray?.Dispose(); _tray = null;
        _replay?.Cancel();
        _audio?.Dispose();
        _capture?.Dispose();
        _renderer?.Dispose();
        // Sessiekaart: het hoofdvenster verdwijnt (Discord ziet niets meer), de kaart blijft tot je hem sluit.
        var summary = !_cardShownForSession ? BuildSummary() : null;
        if (summary != null)
        {
            _overlay.Hide(); _panel.Hide(); _toast.Hide();
            Hide();
            using var card = new SessionCardWindow(summary, _settings);
            card.ShowDialog();
        }
        base.OnFormClosing(e);
    }

    // ---------- systeemvak ----------

    void CreateTray()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("CaptureView openen", null, (_, _) => Reveal());
        menu.Items.Add("Afsluiten", null, (_, _) => Close());
        _tray = new NotifyIcon
        {
            Text = "CaptureView: wacht op beeld",
            ContextMenuStrip = menu,
            Visible = true,
        };
        try { _tray.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { _tray.Icon = SystemIcons.Application; }
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Reveal(); };
    }

    /// <summary>In het systeemvak: na 1,5 s ononderbroken beeld (PS5 aan) het venster tonen.</summary>
    void CheckTrayReveal()
    {
        if (!_trayWaiting || _capture == null) return;
        bool signal = _capture.SinceLastFrame.TotalMilliseconds < 500;
        if (!signal) { _signalSince = DateTime.MaxValue; return; }
        if (_signalSince == DateTime.MaxValue) _signalSince = DateTime.Now;
        if ((DateTime.Now - _signalSince).TotalSeconds >= 1.5)
        {
            Log.Write("Beeld gevonden: venster tonen");
            Reveal();
        }
    }

    void Reveal()
    {
        bool wasWaiting = _trayWaiting;
        _trayWaiting = false;
        if (_tray != null) _tray.Text = "CaptureView";
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (wasWaiting && _settings.StatusBarVisible) ShowOverlay();
    }

    /// <summary>Sessie voorbij (lang geen beeld) en met Windows gestart: terug naar het systeemvak.</summary>
    void HideToTray()
    {
        if (_tray == null || !Visible || !_settings.StartWithWindows) return;
        if (_fullscreen) SetFullscreen(false);
        _overlay.Hide(); _panel.Hide(); _toast.Hide();
        _trayWaiting = true;
        _signalSince = DateTime.MaxValue;
        _tray.Text = "CaptureView: wacht op beeld";
        Hide();
        Log.Write("Geen beeld meer: terug naar het systeemvak");
    }

    void RefreshClips()
    {
        if (!_panel.Visible) return;
        _ = Task.Run(() => ClipLibrary.List()).ContinueWith(t => BeginInvokeSafe(() => _panel.SetClips(t.Result)));
    }

    // ---------- sessiekaart ----------

    /// <summary>Gegevens voor de kaart, of null als de sessie te kort was (of de kaart uit staat).</summary>
    SessionSummary? BuildSummary()
    {
        if (!_settings.SessionCardEnabled) return null;
        var live = _tracker.LiveTime;
        if (live.TotalMinutes < Math.Max(0, _settings.SessionCardMinMinutes)) return null;
        var (best, bestAt) = _tracker.Best;
        List<Moment> moments;
        lock (_session.Moments) moments = [.. _session.Moments];
        var top = moments.Where(m => m.Thumbnail != null)
            .OrderByDescending(m => m.Score).Take(3).OrderBy(m => m.Time)
            .Select(m => (new Bitmap(m.Thumbnail!), m.Wall, m.Manual ? "handmatig" : "automatisch")).ToList();
        return new SessionSummary
        {
            Start = _tracker.FirstFrame ?? _session.Start,
            End = _tracker.LastFrame ?? DateTime.Now,
            LiveTime = live,
            Best = best, BestAt = bestAt,
            Moments = top,
            Folder = _session.Folder,
            SavedClips = moments.Count(m => m.ClipPath != null),
        };
    }

    /// <summary>Lang geen signaal (PS5 uit): kaart tonen en een nieuwe sessie beginnen.</summary>
    void CheckSessionEnd()
    {
        if (_cardShownForSession || _capture == null) return;
        var since = _capture.SinceLastFrame;
        bool idle = since == TimeSpan.MaxValue
            ? _tracker.LastFrame is { } last && (DateTime.Now - last).TotalMinutes >= _settings.SessionCardIdleMinutes
            : since.TotalMinutes >= _settings.SessionCardIdleMinutes;
        if (!idle) return;
        var summary = BuildSummary();
        if (summary == null) { HideToTray(); return; }
        _cardShownForSession = true;
        Log.Write($"Sessie klaar (geen signaal), kaart voor {SessionCard.Duration(summary.LiveTime)}");
        var card = new SessionCardWindow(summary, _settings);
        card.FormClosed += (_, _) => card.Dispose();
        card.Show();
        // Volgende keer beeld = nieuwe sessie
        _session = new GameSession();
        _tracker.Reset(_session);
        if (_highlights != null) _highlights.Session = _session;
        _cardShownForSession = false;
        HideToTray();
    }
}
