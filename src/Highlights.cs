namespace CaptureView;

/// <summary>Eén gemarkeerd moment in deze sessie.</summary>
public sealed class Moment
{
    public required long Time { get; init; }            // Stopwatch, 100 ns
    public required DateTime Wall { get; init; }
    public required double Score { get; init; }         // dB boven het gemiddelde (handmatig: hoog)
    public required bool Manual { get; init; }
    public string? ClipPath { get; set; }
    public Bitmap? Thumbnail { get; set; }
}

/// <summary>Een speelsessie: begint bij het opstarten, map in Video's\CaptureView\&lt;datum-tijd&gt;.</summary>
public sealed class GameSession
{
    public DateTime Start { get; } = DateTime.Now;
    public List<Moment> Moments { get; } = [];
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "CaptureView");
    public string Folder => Path.Combine(Root, Start.ToString("yyyy-MM-dd HH.mm"));

    public string EnsureFolder()
    {
        Directory.CreateDirectory(Folder);
        return Folder;
    }
}

/// <summary>
/// Automatische hoogtepunten: luistert naar het spelgeluid (RMS in blokjes van 50 ms) en vergelijkt dat met
/// een voortschrijdend gemiddelde. Een duidelijke piek wordt een moment; 5 s later gaat 10 s ervoor + 5 s erna
/// uit de ringbuffer naar een mp4. Ook handmatig te markeren.
/// </summary>
sealed class HighlightManager
{
    const double BlockSeconds = 0.05;
    const double WarmupSeconds = 30;       // eerst een betrouwbaar gemiddelde opbouwen
    const double BaselineSeconds = 45;     // lange basis: wat is 'normaal' in dit spel
    const double MinGapSeconds = 60;
    const double MinLoudnessDb = -22;      // absolute ondergrens (dBFS) voor de piek
    const double SustainLimitDb = 6;       // was het vlak ervoor al zo luid boven de basis? dan geen transient
    const double Before = 10, After = 5;
    const int HistoryBlocks = 80;          // 4 s geschiedenis

    readonly ReplayBuffer _ring;
    readonly AppSettings _settings;
    GameSession _session;
    /// <summary>Huidige sessie (wisselt na lang geen signaal).</summary>
    public GameSession Session { get => _session; set => _session = value; }
    readonly SemaphoreSlim _writeGate = new(1, 1);

    // detectie (capture-thread van het geluid)
    double _blockSum;
    int _blockFrames, _blockSize;
    readonly double[] _history = new double[HistoryBlocks]; // dB per blok, ringbuffer
    long _blocks;
    double _baseline = double.NaN, _basePow;
    double _audioSeconds;
    long _lastMoment = long.MinValue;
    readonly Queue<long> _autoTimes = new();   // audiotijd (100 ns) van automatische momenten
    long? _diskBytes;
    double _peakExcess = -99; long _peakSince = long.MinValue;
    long _lastRejectLog = long.MinValue;

    public event Action<Moment>? Saved;
    public event Action<string>? Skipped;
    public event Action<Moment>? Marked;

    public HighlightManager(ReplayBuffer ring, AppSettings settings, GameSession session)
    {
        _ring = ring; _settings = settings; _session = session;
    }


    int Sensitivity => Math.Clamp(_settings.HighlightSensitivity, 1, 10);
    /// <summary>
    /// Hoeveel dB de piek boven het lange gemiddelde moet uitkomen. Bewust streng:
    /// gevoeligheid 1 = 21 dB, 4 (standaard) = 17,3 dB, 5 = 16 dB, 10 = 10 dB.
    /// </summary>
    double ThresholdDb => 22.2 - 1.22 * Sensitivity;
    /// <summary>Hoe steil de stijging t.o.v. de ~1 s ervoor moet zijn: 1 = 13,5 dB … 10 = 8 dB.</summary>
    double RiseDb => 14.1 - 0.61 * Sensitivity;

    double Hist(int ago) => _history[(int)((_blocks - 1 - ago) % HistoryBlocks + HistoryBlocks) % HistoryBlocks];

    /// <summary>Gemiddelde (in vermogen) van de blokken van <paramref name="from"/> tot <paramref name="to"/> geleden.</summary>
    double MeanDb(int from, int to)
    {
        double p = 0; int n = 0;
        for (int a = from; a <= to && a < _blocks; a++) { p += Math.Pow(10, Hist(a) / 10); n++; }
        return n == 0 ? -70 : 10 * Math.Log10(p / n + 1e-12);
    }

    public void OnAudio(float[] samples, int channels, int rate, long start)
    {
        if (_blockSize == 0 || _blockSize != (int)(rate * BlockSeconds)) { _blockSize = (int)(rate * BlockSeconds); _blockSum = 0; _blockFrames = 0; }
        int frames = samples.Length / channels;
        for (int i = 0; i < frames; i++)
        {
            float m = 0;
            for (int c = 0; c < channels; c++) m += samples[i * channels + c];
            m /= channels;
            _blockSum += m * m;
            if (++_blockFrames >= _blockSize)
            {
                double rms = Math.Sqrt(_blockSum / _blockFrames);
                long t = start + (long)i * 10_000_000 / rate;
                Block(Math.Max(-70, 20 * Math.Log10(rms + 1e-9)), t);
                _blockSum = 0; _blockFrames = 0;
            }
        }
    }

    void Block(double db, long time)
    {
        _audioSeconds += BlockSeconds;
        _history[_blocks % HistoryBlocks] = db;
        _blocks++;

        // Lang voortschrijdend gemiddelde (~45 s) in vermogen. Eén blok telt hoogstens 12 dB boven de basis mee,
        // zodat een losse knal hem nauwelijks optilt, maar een blijvend luider spel wel binnen een minuut.
        double p = Math.Pow(10, db / 10);
        if (double.IsNaN(_baseline)) _basePow = p;
        _basePow += BlockSeconds / BaselineSeconds * (Math.Min(p, _basePow * 16) - _basePow);
        _baseline = 10 * Math.Log10(_basePow + 1e-12);

        if (_blocks < HistoryBlocks) return;
        double peak = MeanDb(0, 2);          // laatste 150 ms
        double pre = MeanDb(10, 30);         // 0,5–1,5 s ervoor
        double sustain = MeanDb(10, 70);     // 0,5–3,5 s ervoor
        double excess = peak - _baseline, rise = peak - pre, sustainExcess = sustain - _baseline;

        if (excess > _peakExcess) _peakExcess = excess;
        if (_peakSince == long.MinValue) _peakSince = time;
        if (time - _peakSince >= 60 * 10_000_000L)
        {
            Log.Write($"hoogtepunten: basis {_baseline:0.0} dB, hoogste piek +{_peakExcess:0.0} dB (drempel +{ThresholdDb:0.0}, stijging {RiseDb:0.0}, gevoeligheid {Sensitivity})");
            _peakExcess = -99; _peakSince = time;
        }

        if (!_settings.HighlightsEnabled || _audioSeconds < WarmupSeconds) return;
        if (excess < ThresholdDb) return; // niets bijzonders: niet loggen

        string values = $"piek {peak:0.0} dBFS, basis {_baseline:0.0}, +{excess:0.0} dB, stijging {rise:0.0} dB, ervoor +{sustainExcess:0.0} dB";
        string? reject =
            peak < MinLoudnessDb ? $"te zacht (< {MinLoudnessDb} dBFS)" :
            _baseline < -50 ? "na stilte (menu/opstarten)" :
            rise < RiseDb ? $"geen steile piek (stijging < {RiseDb:0.0})" :
            sustainExcess > SustainLimitDb ? "al luid vlak ervoor (muziek/menu)" :
            _lastMoment != long.MinValue && time - _lastMoment < (long)(MinGapSeconds * 10_000_000) ? $"binnen {MinGapSeconds:0} s na vorige" :
            AutoLastHour(time) >= Math.Max(1, _settings.HighlightMaxPerHour) ? $"maximum {_settings.HighlightMaxPerHour} per uur" :
            null;
        if (reject != null)
        {
            if (_lastRejectLog == long.MinValue || time - _lastRejectLog >= 3 * 10_000_000L)
            {
                Log.Write($"hoogtepunt afgewezen: {reject}; {values}");
                _lastRejectLog = time;
            }
            return;
        }
        Log.Write($"hoogtepunt: {values}");
        _lastMoment = time;
        _autoTimes.Enqueue(time);
        Mark(time, excess, manual: false);
    }

    int AutoLastHour(long now)
    {
        while (_autoTimes.Count > 0 && now - _autoTimes.Peek() >= 3600 * 10_000_000L) _autoTimes.Dequeue();
        return _autoTimes.Count;
    }

    /// <summary>Handmatig: het moment is nu.</summary>
    public void MarkNow()
    {
        long now = MfExtra.Now100ns();
        _lastMoment = now;
        Mark(now, 99, manual: true);
    }

    void Mark(long time, double score, bool manual)
    {
        var moment = new Moment { Time = time, Wall = DateTime.Now, Score = score, Manual = manual };
        lock (_session.Moments) _session.Moments.Add(moment);
        Log.Write($"Moment {(manual ? "handmatig" : $"automatisch (+{score:0.0} dB)")} om {moment.Wall:HH:mm:ss}");
        Marked?.Invoke(moment);
        _ = SaveLater(moment, _session);
    }

    async Task SaveLater(Moment m, GameSession session)
    {
        await Task.Delay(TimeSpan.FromSeconds(After + 0.4));
        await _writeGate.WaitAsync();
        try
        {
            int max = Math.Max(1, _settings.HighlightMaxClips);
            if (session.Moments.Count(x => x.ClipPath != null) >= max) { Skipped?.Invoke($"Maximum van {max} clips bereikt"); return; }
            long limit = (long)Math.Max(100, _settings.HighlightMaxDiskMB) * 1024 * 1024;
            _diskBytes ??= await Task.Run(() => FolderSize(GameSession.Root));
            if (_diskBytes >= limit) { Skipped?.Invoke("Schijflimiet bereikt"); return; }

            var header = _ring.SequenceHeader;
            var frames = _ring.GetVideo(m.Time - (long)(Before * 1e7), m.Time + (long)(After * 1e7));
            if (header == null || frames.Count < 10) { Skipped?.Invoke("Nog geen beeld in de buffer"); return; }
            var audio = _ring.GetAudio(frames[0].Time, frames[^1].Time + 10_000_000L * _ring.FpsDen / _ring.FpsNum, out int rate, out int ch);
            string path = Path.Combine(session.EnsureFolder(), $"moment {m.Wall:HH.mm.ss}{(m.Manual ? " (handmatig)" : "")}.mp4");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await Task.Run(() => Mp4Writer.Write(path, frames, header, _ring.Width, _ring.Height, _ring.FpsNum, _ring.FpsDen, audio, rate, ch));
            long size = new FileInfo(path).Length;
            _diskBytes += size;
            m.ClipPath = path;
            Log.Write($"Clip bewaard: {Path.GetFileName(path)}, {frames.Count} frames, {size / 1e6:0.0} MB, {sw.ElapsedMilliseconds} ms");
            Saved?.Invoke(m);
        }
        catch (Exception ex)
        {
            Log.Write("Clip bewaren mislukt: " + ex);
            Skipped?.Invoke("Bewaren mislukt");
        }
        finally { _writeGate.Release(); }
    }

    static long FolderSize(string dir)
    {
        try { return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch { return 0; }
    }
}
