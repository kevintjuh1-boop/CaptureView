using System.Diagnostics;
using System.Drawing.Imaging;

namespace CaptureView;

/// <summary>
/// Laat de sessiekaart zien, met een veld voor de naam van het spel en de knoppen
/// "Kopieer naar klembord" en "Open map". Elke wijziging wordt meteen als sessie.png bewaard.
/// </summary>
sealed class SessionCardWindow : Form
{
    const int Pad = 24, PreviewW = 760;
    readonly SessionSummary _summary;
    readonly AppSettings _settings;
    readonly TextBox _game = new();
    readonly System.Windows.Forms.Timer _debounce = new() { Interval = 300 };
    readonly System.Windows.Forms.Timer _flash = new() { Interval = 1600 };
    readonly Font _title = Theme.SerifFont(24f, FontStyle.Bold);
    readonly Font _body = Theme.SansFont(14f);
    readonly Font _small = Theme.SansFont(12.5f);
    readonly Font _icon = Theme.IconFont(14f);
    Bitmap? _card;
    Rectangle _previewRect, _fieldRect, _copyRect, _openRect, _closeRect;
    string? _hover;
    string _copyLabel = "Kopieer naar klembord";
    public string PngPath { get; }

    public SessionCardWindow(SessionSummary summary, AppSettings settings)
    {
        _summary = summary; _settings = settings;
        PngPath = Path.Combine(summary.Folder, "sessie.png");
        Text = "CaptureView · sessiekaart";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Background;
        DoubleBuffered = true;
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        _game.BorderStyle = BorderStyle.None;
        _game.BackColor = Theme.Surface;
        _game.ForeColor = Theme.Text;
        _game.Font = _body;
        _game.PlaceholderText = "Naam van het spel (optioneel)";
        _game.Text = settings.LastGameName;
        _game.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
        Controls.Add(_game);
        _debounce.Tick += (_, _) => { _debounce.Stop(); Rebuild(); };
        _flash.Tick += (_, _) => { _flash.Stop(); _copyLabel = "Kopieer naar klembord"; Invalidate(); };
        Rebuild();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(Handle, rounded: true);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = null; // geen focus in het tekstveld, zodat de uitleg ("Naam van het spel") zichtbaar blijft
        Activate();
    }

    void Rebuild()
    {
        _settings.LastGameName = _game.Text.Trim();
        _card?.Dispose();
        _card = SessionCard.Render(_summary, _game.Text);
        Save();
        int ph = _card.Height * PreviewW / _card.Width;
        _closeRect = new Rectangle(Pad + PreviewW - 24, Pad, 24, 24);
        _previewRect = new Rectangle(Pad, Pad + 48, PreviewW, ph);
        int y = _previewRect.Bottom + 20;
        _fieldRect = new Rectangle(Pad, y, PreviewW, 38);
        _game.SetBounds(_fieldRect.X + 12, _fieldRect.Y + 10, _fieldRect.Width - 24, 20);
        y += 38 + 14;
        _copyRect = new Rectangle(Pad, y, 220, 38);
        _openRect = new Rectangle(_copyRect.Right + 10, y, 130, 38);
        ClientSize = new Size(PreviewW + 2 * Pad, y + 38 + Pad);
        Invalidate();
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(_summary.Folder);
            _card!.Save(PngPath, ImageFormat.Png);
        }
        catch (Exception ex) { Log.Write("sessiekaart opslaan: " + ex.Message); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Theme.Prepare(g);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.Clear(Theme.Background);
        using (var border = new Pen(Theme.Border)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        using var text = new SolidBrush(Theme.Text);
        using var muted = new SolidBrush(Theme.TextMuted);

        g.DrawString("Sessiekaart", _title, text, Pad - 2, Pad - 6);
        g.DrawString(Theme.IconClose, _icon, _hover == "close" ? text : muted, _closeRect.X + 4, _closeRect.Y + 5);
        if (_card != null) g.DrawImage(_card, _previewRect);
        using (var pen = new Pen(Theme.Border)) g.DrawRectangle(pen, _previewRect);

        using (var p = Theme.RoundRect(_fieldRect, 6))
        using (var b = new SolidBrush(Theme.Surface))
        using (var pen = new Pen(_game.Focused ? Theme.Accent : Theme.Border))
        { g.FillPath(b, p); g.DrawPath(pen, p); }

        Button(g, _copyRect, _copyLabel, primary: true, _hover == "copy");
        Button(g, _openRect, "Open map", primary: false, _hover == "open");
        string hint = Path.GetFileName(_summary.Folder);
        var hs = g.MeasureString(hint, _small);
        g.DrawString(hint, _small, muted, _previewRect.Right - hs.Width, _copyRect.Y + (_copyRect.Height - hs.Height) / 2);
    }

    void Button(Graphics g, Rectangle r, string label, bool primary, bool hover)
    {
        using var path = Theme.RoundRect(r, 6);
        var bg = primary ? (hover ? Color.FromArgb(0xF0, 0x84, 0x4E) : Theme.Accent) : (hover ? Theme.SurfaceHover : Theme.Surface);
        using (var b = new SolidBrush(bg)) g.FillPath(b, path);
        if (!primary) using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
        using var fg = new SolidBrush(primary ? Theme.Background : Theme.Text);
        var s = g.MeasureString(label, _body);
        g.DrawString(label, _body, fg, r.X + (r.Width - s.Width) / 2, r.Y + (r.Height - s.Height) / 2);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? h = _copyRect.Contains(e.Location) ? "copy" : _openRect.Contains(e.Location) ? "open" : _closeRect.Contains(e.Location) ? "close" : null;
        Cursor = h != null ? Cursors.Hand : Cursors.Default;
        if (h != _hover) { _hover = h; Invalidate(); }
    }


    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (_closeRect.Contains(e.Location)) { Close(); return; }
        if (_copyRect.Contains(e.Location)) { Copy(); return; }
        if (_openRect.Contains(e.Location)) { OpenFolder(); return; }
        if (_fieldRect.Contains(e.Location)) { _game.Focus(); return; }
        NativeDrag();
    }

    void Copy()
    {
        if (_debounce.Enabled) { _debounce.Stop(); Rebuild(); }
        try
        {
            Clipboard.SetImage(_card!);
            _copyLabel = "Gekopieerd";
        }
        catch (Exception ex) { Log.Write("klembord: " + ex.Message); _copyLabel = "Kopiëren mislukt"; }
        _flash.Stop(); _flash.Start();
        Invalidate();
    }

    void OpenFolder()
    {
        if (_debounce.Enabled) { _debounce.Stop(); Rebuild(); }
        try { Process.Start("explorer.exe", $"/select,\"{PngPath}\""); }
        catch (Exception ex) { Log.Write("map openen: " + ex.Message); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        if (keyData == (Keys.Control | Keys.C) && !_game.Focused) { Copy(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_debounce.Enabled) { _debounce.Stop(); Rebuild(); }
        _settings.Save();
        base.OnFormClosing(e);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ReleaseCapture();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    void NativeDrag() { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _debounce.Dispose(); _flash.Dispose(); _card?.Dispose(); _summary.Dispose();
            _title.Dispose(); _body.Dispose(); _small.Dispose(); _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
