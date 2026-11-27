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
    const double WarmupSeconds = 8;
    const double MinGapSeconds = 25;
    const double Before = 10, After = 5;

    readonly ReplayBuffer _ring;
    readonly AppSettings _settings;
    GameSession _session;
    /// <summary>Huidige sessie (wisselt na lang geen signaal).</summary>
    public GameSession Session { get => _session; set => _session = value; }
    readonly SemaphoreSlim _writeGate = new(1, 1);

    // detectie (capture-thread van het geluid)
    double _blockSum;
    int _blockFrames, _blockSize;
    readonly double[] _recent = new double[3];
    int _recentCount;
    double _baseline = -60;
    double _audioSeconds;
    long _lastMoment = long.MinValue;
    long? _diskBytes;
    double _peakExcess = -99; DateTime _peakSince = DateTime.Now;

    public event Action<Moment>? Saved;
    public event Action<string>? Skipped;
    public event Action<Moment>? Marked;

    public HighlightManager(ReplayBuffer ring, AppSettings settings, GameSession session)
    {
        _ring = ring; _settings = settings; _session = session;
    }


    /// <summary>Drempel in dB boven het gemiddelde: gevoeligheid 1 (alleen grote knallen) … 10 (veel momenten).</summary>
    double ThresholdDb => 16 - Math.Clamp(_settings.HighlightSensitivity, 1, 10);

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
        _recent[_recentCount++ % 3] = db;
        double shortDb = _recentCount >= 3 ? (_recent[0] + _recent[1] + _recent[2]) / 3 : db;

        // Voortschrijdend gemiddelde (~8 s). Pieken tellen maar beperkt mee, zodat één knal de drempel niet optilt.
        double alpha = BlockSeconds / 8.0;
        _baseline += alpha * (Math.Min(db, _baseline + 6) - _baseline);

        double excess = shortDb - _baseline;
        if (excess > _peakExcess) _peakExcess = excess;
        if ((DateTime.Now - _peakSince).TotalSeconds >= 60)
        {
            Log.Write($"hoogtepunten: gemiddelde {_baseline:0.0} dB, hoogste piek +{_peakExcess:0.0} dB (drempel +{ThresholdDb:0})");
            _peakExcess = -99; _peakSince = DateTime.Now;
        }

        if (!_settings.HighlightsEnabled || _audioSeconds < WarmupSeconds) return;
        if (shortDb < -32 || excess < ThresholdDb) return;
        if (_baseline < -50) return; // van stilte naar geluid (menu, PS5 net aan) is geen hoogtepunt
        if (_lastMoment != long.MinValue && time - _lastMoment < (long)(MinGapSeconds * 10_000_000)) return;
        _lastMoment = time;
        Mark(time, excess, manual: false);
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
