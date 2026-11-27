using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace CaptureView;

/// <summary>
/// "Nog een keer": speelt de laatste seconden uit de ringbuffer vertraagd af in het hoofdvenster zelf
/// (dat is wat Discord ziet). Eigen thread: decoderen, op tempo tonen (60 Hz voor vloeiende animaties),
/// en daarna een rustige overgang terug naar live.
/// </summary>
sealed class ReplayPlayer
{
    readonly VideoRenderer _renderer;
    readonly ReplayBuffer _ring;
    readonly AudioPassthrough _audio;
    Thread? _thread;
    volatile bool _cancel;

    public double Seconds { get; set; } = 10;
    public double Speed { get; set; } = 0.5;
    public bool Active => _thread is { IsAlive: true };

    public ReplayPlayer(VideoRenderer renderer, ReplayBuffer ring, AudioPassthrough audio)
    {
        _renderer = renderer; _ring = ring; _audio = audio;
    }

    /// <summary>Starten, of (tijdens een herhaling) meteen terug naar live.</summary>
    public void Toggle()
    {
        if (Active) { _cancel = true; return; }
        if (!_renderer.ReplayAvailable) { Log.Write("Nog een keer: nog geen buffer"); return; }
        _cancel = false;
        _thread = new Thread(Run) { IsBackground = true, Name = "Replay", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Cancel() => _cancel = true;

    [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
    [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);

    void Run()
    {
        H264Decoder? decoder = null;
        IMFSample? pending = null;
        bool started = false;
        timeBeginPeriod(1);
        try
        {
            long latest = _ring.LatestVideoTime ?? 0;
            var frames = _ring.GetVideo(latest - (long)(Seconds * 10_000_000), latest);
            var header = _ring.SequenceHeader;
            if (frames.Count < 15 || header == null) { Log.Write($"Nog een keer: te weinig buffer ({frames.Count} frames)"); return; }
            long vStart = frames[0].Time, vEnd = frames[^1].Time;
            var audio = _ring.GetAudio(vStart, vEnd, out int rate, out int ch);
            int w = _ring.Width, h = _ring.Height;
            long frameDur = 10_000_000L * _ring.FpsDen / Math.Max(1, _ring.FpsNum);
            Log.Write($"Nog een keer: {frames.Count} frames, {(vEnd - vStart) / 1e7:0.0} s, geluid {audio.Length / Math.Max(1, ch) / (double)Math.Max(1, rate):0.0} s, snelheid {Speed}");

            decoder = new H264Decoder(w, h, _ring.FpsNum, _ring.FpsDen);
            int next = 0;
            // Volgend gedecodeerd frame ophalen (invoer bijvoeren tot de decoder iets teruggeeft).
            IMFSample? Decode()
            {
                while (true)
                {
                    var o = decoder!.TryGetOutput();
                    if (o != null) return o;
                    if (next >= frames.Count) return null;
                    var f = frames[next];
                    var data = next == 0 ? [.. header, .. f.Data] : f.Data;
                    decoder.Feed(data, f.Time, frameDur);
                    next++;
                }
            }
            pending = Decode();
            if (pending == null) { Log.Write("Nog een keer: decoder gaf niets terug"); return; }

            var overlay = new ReplayOverlay(VideoRenderer.Now) { SpeedLabel = Speed == 0.5 ? "0,5×" : $"{Speed:0.##}×".Replace('.', ',') };
            _renderer.BeginReplay(overlay);
            _audio.StartReplay(audio, rate, ch, Speed, 0.7f);
            started = true;

            double t0 = VideoRenderer.Now;
            double tick = 1.0 / 60;
            double nextTick = t0;
            int shown = 0;
            double decodeMs = 0;
            var sw = new System.Diagnostics.Stopwatch();
            while (!_cancel)
            {
                double now = VideoRenderer.Now;
                long mediaT = vStart + (long)((now - t0) * Speed * 10_000_000);
                overlay.Progress = (double)(mediaT - vStart) / Math.Max(1, vEnd - vStart);
                // Toon het laatste frame waarvan de tijd al bereikt is.
                while (pending != null && pending.SampleTime <= mediaT)
                {
                    Show(pending, w, h, decoder);
                    pending.Dispose();
                    shown++;
                    sw.Restart();
                    pending = Decode();
                    decodeMs += sw.Elapsed.TotalMilliseconds;
                }
                _renderer.RenderReplay();
                if (pending == null && mediaT >= vEnd) break;

                nextTick += tick;
                double wait = nextTick - VideoRenderer.Now;
                if (wait > 0.002) Thread.Sleep((int)(wait * 1000));
                else if (wait < -0.1) nextTick = VideoRenderer.Now; // achterstand niet inhalen
            }
            Log.Write($"Nog een keer: {shown} frames getoond, decoderen gem. {decodeMs / Math.Max(1, shown):0.0} ms{(_cancel ? ", afgebroken" : "")}");

            if (!_cancel)
            {
                // Natuurlijk einde: balken schuiven weg op het laatste frame, dan crossfade naar live.
                overlay.BeginBarsOut(VideoRenderer.Now);
                double until = VideoRenderer.Now + 0.45;
                while (!_cancel && VideoRenderer.Now < until)
                {
                    _renderer.RenderReplay();
                    Thread.Sleep(16);
                }
            }
            _audio.EndReplay();
            _renderer.EndReplay(_cancel ? 0.3 : 0.5);
        }
        catch (Exception ex)
        {
            Log.Write("Nog een keer mislukt: " + ex);
            if (started) { _audio.EndReplay(); _renderer.EndReplay(0.2); }
        }
        finally
        {
            pending?.Dispose();
            decoder?.Dispose();
            timeEndPeriod(1);
        }
    }

    void Show(IMFSample sample, int w, int h, H264Decoder decoder)
    {
        using var buf = sample.ConvertToContiguousBuffer();
        buf.Lock(out IntPtr p, out _, out int len);
        try
        {
            if (len >= decoder.Pitch * (decoder.PlaneHeight + h / 2))
                _renderer.UploadReplayFrame(p, decoder.Pitch, w, h, decoder.PlaneHeight);
        }
        finally { buf.Unlock(); }
    }
}
