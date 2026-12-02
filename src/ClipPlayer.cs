using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace CaptureView;

/// <summary>
/// Clipgalerij: speelt een bewaard moment (mp4) af in het hoofdvenster zelf, dus ook in de Discord-stream.
/// Zelfde weg als "Nog een keer": filmbalken met onderschrift, geluid via de herhaal-mixer, daarna terug naar live.
/// </summary>
sealed class ClipPlayer
{
    readonly VideoRenderer _renderer;
    readonly AudioPassthrough _audio;
    Thread? _thread;
    volatile bool _cancel;

    static readonly Guid PdDuration = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

    public bool Active => _thread is { IsAlive: true };

    public ClipPlayer(VideoRenderer renderer, AudioPassthrough audio)
    {
        _renderer = renderer; _audio = audio;
    }

    public void Play(string path, string caption)
    {
        if (Active) { _cancel = true; _thread!.Join(1000); }
        _cancel = false;
        _thread = new Thread(() => Run(path, caption)) { IsBackground = true, Name = "Clip", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Cancel() => _cancel = true;

    // Bediening (zoals de LivePlay-speler): alleen actief zolang er een clip speelt.
    volatile bool _pauseRequest;
    long _seekRequest;              // 100 ns, opgeteld; 0 = niets
    volatile int _speedRequest;     // 0 = niets, 1 = 1×, 2 = 0,5×

    /// <summary>Meldt (op de clip-thread) dat afspelen niet lukte; het beeld is dan al terug naar live.</summary>
    public event Action<string>? Failed;

    public void TogglePause() => _pauseRequest = true;
    public void SeekBy(double seconds) => Interlocked.Add(ref _seekRequest, (long)(seconds * 10_000_000));
    public void ToggleSpeed() => _speedRequest = 3;

    static string Clock(double s) { int t = (int)Math.Max(0, s); return $"{t / 60}:{t % 60:00}"; }

    [DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
    [DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);

    static IMFSourceReader OpenReader(string path, bool video)
    {
        using var attrs = MediaFactory.MFCreateAttributes(2);
        if (video) attrs.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1u);
        var reader = MediaFactory.MFCreateSourceReaderFromURL(path, attrs);
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        using var type = MediaFactory.MFCreateMediaType();
        if (video)
        {
            reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            type.Set(MfGuids.MT_MAJOR_TYPE, MfGuids.MediaType_Video);
            type.Set(MfGuids.MT_SUBTYPE, MfGuids.NV12);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, type);
        }
        else
        {
            reader.SetStreamSelection(SourceReaderIndex.FirstAudioStream, true);
            type.Set(MfGuids.MT_MAJOR_TYPE, MfExtra.MediaType_Audio);
            type.Set(MfGuids.MT_SUBTYPE, MfExtra.AudioFloat);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstAudioStream, type);
        }
        return reader;
    }

    /// <summary>Al het geluid van de clip in één keer decoderen (15 s is klein).</summary>
    static float[] ReadAudio(string path, out int rate, out int channels)
    {
        rate = 48000; channels = 2;
        IMFSourceReader reader;
        try { reader = OpenReader(path, video: false); }
        catch (Exception ex) { Log.Write("Clip: geen geluid (" + ex.Message.Split('\n')[0] + ")"); return []; }
        using (reader)
        {
            using (var t = reader.GetCurrentMediaType(SourceReaderIndex.FirstAudioStream))
            {
                rate = (int)t.GetUInt32(MfExtra.MT_AUDIO_SAMPLES_PER_SECOND);
                channels = (int)t.GetUInt32(MfExtra.MT_AUDIO_NUM_CHANNELS);
            }
            var all = new List<float>(rate * channels * 16);
            while (true)
            {
                using var s = reader.ReadSample(SourceReaderIndex.FirstAudioStream, SourceReaderControlFlag.None, out _, out var flags, out _);
                if (s != null)
                {
                    using var buf = s.ConvertToContiguousBuffer();
                    buf.Lock(out IntPtr p, out _, out int len);
                    try
                    {
                        var chunk = new float[len / 4];
                        Marshal.Copy(p, chunk, 0, chunk.Length);
                        all.AddRange(chunk);
                    }
                    finally { buf.Unlock(); }
                }
                if ((flags & SourceReaderFlag.EndOfStream) != 0 || (flags & SourceReaderFlag.Error) != 0) break;
            }
            return [.. all];
        }
    }

    void Run(string path, string caption)
    {
        bool started = false;
        timeBeginPeriod(1);
        IMFSourceReader? reader = null;
        try
        {
            var audio = ReadAudio(path, out int rate, out int ch);
            reader = OpenReader(path, video: true);
            int w, h, stride;
            using (var t = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            {
                (w, h) = MfGuids.Unpack(t.GetUInt64(MfGuids.MT_FRAME_SIZE));
                stride = w;
                try { stride = Math.Abs((int)t.GetUInt32(MfGuids.MT_DEFAULT_STRIDE)); } catch { }
            }
            long duration = 0;
            try { duration = Convert.ToInt64(reader.GetPresentationAttribute(SourceReaderIndex.MediaSource, PdDuration).Value); } catch { }
            Log.Write($"Clip afspelen: {Path.GetFileName(path)}, {w}x{h}, {duration / 1e7:0.0} s, geluid {audio.Length / Math.Max(1, ch) / (double)Math.Max(1, rate):0.0} s");

            IMFSample? Next()
            {
                while (true)
                {
                    var s = reader!.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlag.None, out _, out var flags, out _);
                    if (s != null) return s;
                    if ((flags & (SourceReaderFlag.EndOfStream | SourceReaderFlag.Error)) != 0) return null;
                }
            }

            // Waakhond: geen eerste beeld = meteen melden; live blijft gewoon staan (de "handoff": de
            // herhaal-laag gaat pas over het live beeld heen als het eerste clip-frame klaar is).
            var pending = Next();
            if (pending == null) { Log.Write("Clip: geen beeld"); Failed?.Invoke("De clip bevat geen beeld."); return; }
            long vStart = pending.SampleTime;
            long vEnd = duration > 0 ? duration : vStart + 15 * 10_000_000L;
            double total = Math.Max(0.1, (vEnd - vStart) / 1e7);
            const long FrameTol = 10_000_000 / 120;

            // Naar een tijd springen: de reader zet zich op het keyframe ervoor, daarna doordecoderen tot het doel.
            IMFSample? SeekTo(double seconds)
            {
                long target = vStart + (long)(seconds * 1e7);
                reader!.SetCurrentPosition(target);
                while (true)
                {
                    var s = Next();
                    if (s == null) return null;
                    if (s.SampleTime + FrameTol < target) { s.Dispose(); continue; }
                    return s;
                }
            }

            bool paused = false;
            double speed = 1, pos = 0;
            _pauseRequest = false; _speedRequest = 0; Interlocked.Exchange(ref _seekRequest, 0);
            string Label() => $"{caption}  ·  {Clock(pos)} / {Clock(total)}" + (speed < 1 ? "  ·  0,5×" : "") + (paused ? "  ·  pauze" : "");

            var overlay = new ReplayOverlay(VideoRenderer.Now) { Caption = "Terugkijken.", SpeedLabel = Label() };
            _renderer.BeginReplay(overlay);
            if (audio.Length > 0) _audio.StartClip(audio, rate, ch);
            started = true;

            double last = VideoRenderer.Now, tick = 1.0 / 60, nextTick = last;
            while (!_cancel)
            {
                double now = VideoRenderer.Now, dt = now - last;
                last = now;

                if (_pauseRequest)
                {
                    _pauseRequest = false;
                    paused = !paused;
                    _audio.ClipPaused(paused);
                }
                if (_speedRequest != 0)
                {
                    _speedRequest = 0;
                    speed = speed < 1 ? 1 : 0.5;
                    _audio.ClipSpeed(speed);
                }
                long seek = Interlocked.Exchange(ref _seekRequest, 0);
                if (seek != 0)
                {
                    double target = Math.Clamp(pos + seek / 1e7, 0, Math.Max(0, total - 0.1));
                    pending?.Dispose();
                    pending = SeekTo(target);
                    pos = target;
                    _audio.ClipSeek(target);
                    if (pending != null) { Show(pending, w, h, stride); pending.Dispose(); pending = Next(); }
                }
                if (!paused) pos = Math.Min(total, pos + dt * speed);

                long mediaT = vStart + (long)(pos * 1e7);
                while (pending != null && pending.SampleTime <= mediaT)
                {
                    Show(pending, w, h, stride);
                    pending.Dispose();
                    pending = Next();
                }
                overlay.Progress = pos / total;
                var label = Label();
                if (label != overlay.SpeedLabel) overlay.SpeedLabel = label;
                _renderer.RenderReplay();
                if (pending == null && !paused && pos >= total) break;

                nextTick += tick;
                double wait = nextTick - VideoRenderer.Now;
                if (wait > 0.002) Thread.Sleep((int)(wait * 1000));
                else if (wait < -0.1) nextTick = VideoRenderer.Now;
            }
            pending?.Dispose();

            if (!_cancel)
            {
                overlay.BeginBarsOut(VideoRenderer.Now);
                double until = VideoRenderer.Now + 0.45;
                while (!_cancel && VideoRenderer.Now < until) { _renderer.RenderReplay(); Thread.Sleep(16); }
            }
            _audio.EndReplay();
            _renderer.EndReplay(_cancel ? 0.3 : 0.5);
        }
        catch (Exception ex)
        {
            Log.Write("Clip afspelen mislukt: " + ex);
            if (started) { _audio.EndReplay(); _renderer.EndReplay(0.2); }
            Failed?.Invoke(ex is FileNotFoundException ? "Het bestand bestaat niet meer." : "Afspelen lukte niet.");
        }
        finally
        {
            reader?.Dispose();
            timeEndPeriod(1);
        }
    }

    void Show(IMFSample sample, int w, int h, int stride)
    {
        using var buf = sample.ConvertToContiguousBuffer();
        buf.Lock(out IntPtr p, out _, out int len);
        try
        {
            // Het UV-vlak begint na de (mogelijk opgevulde) Y-hoogte: afleiden uit de buffergrootte.
            int planeH = Math.Max(h, len * 2 / 3 / Math.Max(1, stride));
            if (len >= stride * (planeH + h / 2))
                _renderer.UploadReplayFrame(p, stride, w, h, planeH);
        }
        finally { buf.Unlock(); }
    }
}
