using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CaptureView;

/// <summary>
/// Speelt het geluid van de capture-kaart af in dit programma zelf (WASAPI, kleine buffers),
/// zodat Discord het meeneemt bij het delen van het venster. Houdt de buffer bewust kort zodat
/// het geluid niet achter gaat lopen op het beeld, en verbindt zelf opnieuw als de kaart wegvalt.
/// </summary>
public sealed class AudioPassthrough : IDisposable
{
    const int CaptureBufferMs = 10;
    const int OutputLatencyMs = 20;
    const int BaseBufferMs = 25;      // minimale voorraad tegen haperen (de uitvoer leest in blokken van ~10 ms)
    const int TrimMarginMs = 35;      // boven doel + marge: overschot weggooien

    readonly Func<string> _deviceMatch;
    readonly Func<string> _outputMatch;
    readonly System.Threading.Timer _watchdog;
    readonly object _lock = new();
    WasapiCapture? _capture;
    WasapiOut? _output;
    BufferedWaveProvider? _buffer;
    VolumeSampleProvider? _volume;
    ReplayMixer? _mixer;

    /// <summary>Ringbuffer voor de herhaling (null = niet bijhouden).</summary>
    public ReplayBuffer? Ring { get; set; }
    volatile bool _failed = true;
    bool _disposed;
    float _level = 1f;
    bool _muted;
    int _delayMs;
    byte[] _discard = new byte[0];

    public string Status { get; private set; } = "Geluid zoeken…";
    public string? DeviceName { get; private set; }
    public bool IsRunning => !_failed;
    public event Action? StatusChanged;

    public AudioPassthrough(Func<string> deviceMatch, Func<string> outputMatch, float volume, bool muted, int delayMs)
    {
        _deviceMatch = deviceMatch;
        _outputMatch = outputMatch;
        _level = volume;
        _muted = muted;
        _delayMs = delayMs;
        _watchdog = new System.Threading.Timer(_ => Tick(), null, 0, 1000);
    }

    public bool Muted
    {
        get => _muted;
        set { _muted = value; ApplyVolume(); }
    }

    public float Volume
    {
        get => _level;
        set { _level = Math.Clamp(value, 0f, 1f); ApplyVolume(); }
    }

    /// <summary>Extra vertraging (ms) als het geluid vóór het beeld uit loopt.</summary>
    public int DelayMs
    {
        get => _delayMs;
        set
        {
            _delayMs = Math.Clamp(value, 0, 300);
            lock (_lock)
            {
                // Direct toepassen: buffer leegmaken en opnieuw vullen met stilte tot het nieuwe doel.
                if (_buffer != null) { _buffer.ClearBuffer(); PrefillSilence(); }
            }
        }
    }

    void ApplyVolume()
    {
        var v = _volume;
        if (v != null) v.Volume = _muted ? 0f : _level;
    }

    int TargetBytes(WaveFormat f) => f.AverageBytesPerSecond / 1000 * (BaseBufferMs + _delayMs) / f.BlockAlign * f.BlockAlign;

    void PrefillSilence()
    {
        if (_buffer == null) return;
        var silence = new byte[TargetBytes(_buffer.WaveFormat)];
        _buffer.AddSamples(silence, 0, silence.Length);
    }

    void Tick()
    {
        if (_disposed || !_failed) return;
        lock (_lock)
        {
            if (_disposed || !_failed) return;
            Stop();
            try { Start(); }
            catch (Exception ex)
            {
                Stop();
                SetStatus(ex is NoDeviceException ? ex.Message : $"Geluid mislukt: {ex.Message}");
                Log.Write("Geluid fout: " + ex);
            }
        }
    }

    sealed class NoDeviceException(string msg) : Exception(msg);

    /// <summary>Herkenbare namen van capture-kaarten, voor "Automatisch".</summary>
    static readonly string[] CaptureHints = ["C1-1", "capture", "hdmi", "usb3 audio", "elgato", "cam link", "avermedia", "hd60", "4k60", "4k x"];

    /// <summary>Precies dezelfde naam eerst, anders een apparaat waar de tekst in voorkomt.</summary>
    static MMDevice? Pick(List<MMDevice> devices, string match)
    {
        if (match.Length == 0) return null;
        return devices.FirstOrDefault(d => string.Equals(d.FriendlyName, match, StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault(d => d.FriendlyName.Contains(match, StringComparison.OrdinalIgnoreCase));
    }

    static MMDevice PickOutput(MMDeviceEnumerator enumerator, string match)
    {
        if (match.Length > 0)
        {
            var outs = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            var chosen = Pick(outs, match);
            foreach (var d in outs) if (d != chosen) d.Dispose();
            if (chosen != null) return chosen;
            Log.Write($"Afspeelapparaat '{match}' niet gevonden, standaardapparaat gebruikt");
        }
        return enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }

    /// <summary>Namen van alle actieve geluidsingangen (opnameapparaten).</summary>
    public static List<string> ListInputs() => ListEndpoints(DataFlow.Capture);

    /// <summary>Namen van alle actieve afspeelapparaten.</summary>
    public static List<string> ListOutputs() => ListEndpoints(DataFlow.Render);

    static List<string> ListEndpoints(DataFlow flow)
    {
        var names = new List<string>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var d in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (d) names.Add(d.FriendlyName);
            }
        }
        catch (Exception ex) { Log.Write("Geluidsapparaten opsommen mislukt: " + ex.Message); }
        names.Sort(StringComparer.CurrentCultureIgnoreCase);
        return names;
    }

    public string? OutputName { get; private set; }

    void Start()
    {
        using var enumerator = new MMDeviceEnumerator();
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
        string match = _deviceMatch();
        var dev = Pick(devices, match)
               ?? devices.FirstOrDefault(d => CaptureHints.Any(h => d.FriendlyName.Contains(h, StringComparison.OrdinalIgnoreCase)));
        foreach (var d in devices) if (d != dev) d.Dispose();
        if (dev == null)
            throw new NoDeviceException(match.Length > 0 ? $"Geluidsbron niet gevonden: {match}" : "Geen geluid van de kaart gevonden");

        DeviceName = dev.FriendlyName;
        _capture = new WasapiCapture(dev, true, CaptureBufferMs);
        var format = _capture.WaveFormat;

        _buffer = new BufferedWaveProvider(format, TimeSpan.FromSeconds(1))
        {
            DiscardOnBufferOverflow = true,
            ReadFully = true, // stilte bij een tekort in plaats van stoppen
        };
        _discard = new byte[format.AverageBytesPerSecond];
        PrefillSilence();

        _mixer = new ReplayMixer(_buffer.ToSampleProvider());
        _volume = new VolumeSampleProvider(_mixer);
        ApplyVolume();

        var renderDevice = PickOutput(enumerator, _outputMatch());
        _renderDevice = renderDevice;
        OutputName = renderDevice.FriendlyName;
        _output = new WasapiOut(renderDevice, AudioClientShareMode.Shared, true, OutputLatencyMs);
        _output.Init(new SampleToWaveProvider(_volume));
        _output.PlaybackStopped += (_, e) => { if (e.Exception != null) Fail("Geluid weggevallen, opnieuw verbinden…"); };

        _capture.DataAvailable += OnData;
        _capture.RecordingStopped += (_, e) => { if (e.Exception != null || !_disposed) Fail("Geluid weggevallen, opnieuw verbinden…"); };

        _output.Play();
        _capture.StartRecording();
        Log.Write($"Geluid: {dev.FriendlyName} [{format}] -> {renderDevice.FriendlyName} [{renderDevice.AudioClient.MixFormat}], doelbuffer {BaseBufferMs + _delayMs} ms");
        _failed = false;
        SetStatus("Geluid actief");
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        var buf = _buffer;
        if (buf == null) return;
        buf.AddSamples(e.Buffer, 0, e.BytesRecorded);
        if (Ring != null) FeedRing(buf.WaveFormat, e);
        if (buf.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat || buf.WaveFormat is WaveFormatExtensible) TrackPeak(e);
        if (SyncProbe.Enabled && buf.WaveFormat.BitsPerSample == 32)
            SyncProbe.Audio(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded)),
                            buf.WaveFormat.Channels, buf.WaveFormat.SampleRate, buf.BufferedDuration.TotalMilliseconds);

        // Klokken van kaart en geluidskaart lopen nooit precies gelijk: snoei als de voorraad te groot wordt.
        var f = buf.WaveFormat;
        int target = TargetBytes(f);
        int limit = target + f.AverageBytesPerSecond / 1000 * TrimMarginMs;
        int buffered = buf.BufferedBytes;
        if (buffered > limit)
        {
            int drop = (buffered - target) / f.BlockAlign * f.BlockAlign;
            if (drop > 0) buf.Read(_discard.AsSpan(0, Math.Min(drop, _discard.Length)));
        }
    }

    void FeedRing(WaveFormat f, WaveInEventArgs e)
    {
        int ch = f.Channels;
        float[] samples;
        if (f.BitsPerSample == 32 && (f.Encoding == WaveFormatEncoding.IeeeFloat || f.Encoding == WaveFormatEncoding.Extensible))
        {
            samples = new float[e.BytesRecorded / 4];
            Buffer.BlockCopy(e.Buffer, 0, samples, 0, samples.Length * 4);
        }
        else if (f.BitsPerSample == 16)
        {
            var s16 = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(e.Buffer.AsSpan(0, e.BytesRecorded));
            samples = new float[s16.Length];
            for (int i = 0; i < s16.Length; i++) samples[i] = s16[i] / 32768f;
        }
        else return;
        if (samples.Length < ch) return;
        long now = MfExtra.Now100ns();
        long start = now - (long)(samples.Length / ch) * 10_000_000 / f.SampleRate;
        Ring!.AddAudio(start, samples, f.SampleRate, ch);
        SampleTap?.Invoke(samples, ch, f.SampleRate, start);
    }

    /// <summary>Elk stuk binnenkomend geluid als float (voor de hoogtepunt-detectie). Capture-thread.</summary>
    public event Action<float[], int, int, long>? SampleTap;

    /// <summary>Herhaling: live geluid vervaagt, het buffergeluid speelt op <paramref name="speed"/> en zachter.</summary>
    public void StartReplay(float[] data, int rate, int channels, double speed, float gain)
    {
        var m = _mixer;
        if (m != null) m.Start(data, rate, channels, speed, gain);
    }

    /// <summary>Herhaling klaar: buffergeluid uit, live komt rustig terug.</summary>
    public void StartClip(float[] data, int rate, int channels) => _mixer?.Start(data, rate, channels, 1.0, 0.85f, hold: true);
    public void ClipPaused(bool p) => _mixer?.SetPaused(p);
    public void ClipSeek(double seconds) => _mixer?.Seek(seconds);
    public void ClipSpeed(double speed) => _mixer?.SetSpeed(speed);
    public void EndReplay() => _mixer?.Stop();

    MMDevice? _renderDevice;
    float _peak;

    /// <summary>Diagnose: wat Windows ziet dat dit programma afspeelt (dit is ook wat Discord oppikt).</summary>
    float SessionPeak()
    {
        try
        {
            var sessions = _renderDevice?.AudioSessionManager.Sessions;
            if (sessions == null) return -1;
            int pid = Environment.ProcessId;
            for (int i = 0; i < sessions.Count; i++)
                if (sessions[i].GetProcessID == pid) return sessions[i].AudioMeterInformation.MasterPeakValue;
            return -2;
        }
        catch { return -3; }
    }
    DateTime _peakSince = DateTime.Now;
    /// <summary>Diagnose: hoogste niveau per 30 s (32-bit float samples), en hoeveel er gebufferd is.</summary>
    void TrackPeak(WaveInEventArgs e)
    {
        if (_buffer?.WaveFormat.BitsPerSample != 32) return;
        var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(e.Buffer.AsSpan(0, e.BytesRecorded));
        foreach (var s in samples) { var a = Math.Abs(s); if (a > _peak) _peak = a; }
        if ((DateTime.Now - _peakSince).TotalSeconds >= 30)
        {
            Log.Write($"geluid piek={_peak:0.000} buffer={_buffer.BufferedDuration.TotalMilliseconds:0} ms muted={_muted} uitvoer-piek={SessionPeak():0.000}");
            _peak = 0; _peakSince = DateTime.Now;
        }
    }

    void Fail(string message)
    {
        if (_disposed) return;
        _failed = true;
        SetStatus(message);
    }

    void SetStatus(string s)
    {
        Status = s;
        StatusChanged?.Invoke();
    }

    void Stop()
    {
        _failed = true;
        try { if (_capture != null) { _capture.DataAvailable -= OnData; _capture.StopRecording(); } } catch { }
        try { _capture?.Dispose(); } catch { }
        try { _output?.Stop(); } catch { }
        try { _output?.Dispose(); } catch { }
        _capture = null; _output = null; _buffer = null; _volume = null; _mixer = null;
    }

    /// <summary>Opnieuw opbouwen, bijvoorbeeld na het wisselen van het standaard-uitvoerapparaat.</summary>
    public void Restart()
    {
        lock (_lock) { Stop(); }
    }

    public void Dispose()
    {
        _disposed = true;
        _watchdog.Dispose();
        lock (_lock) { Stop(); }
    }
}
