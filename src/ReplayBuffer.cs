namespace CaptureView;

/// <summary>Eén gecodeerd H.264-frame (Annex B) met de tijd waarop het binnenkwam (Stopwatch, 100 ns).</summary>
public sealed record EncodedFrame(long Time, bool Key, byte[] Data);

/// <summary>Een stuk geluid (interleaved float) met de tijd van het eerste sample (Stopwatch, 100 ns).</summary>
public sealed record AudioChunk(long Time, float[] Samples);

/// <summary>
/// Ringbuffer in het geheugen met de laatste ~20 s beeld (H.264) en geluid (float PCM), op dezelfde klok.
/// Video wordt per GOP weggegooid zodat de buffer altijd met een keyframe begint.
/// </summary>
public sealed class ReplayBuffer
{
    readonly object _lock = new();
    readonly List<EncodedFrame> _video = new(1400);
    readonly LinkedList<AudioChunk> _audio = new();
    long _capacity;

    public ReplayBuffer(double seconds) => _capacity = (long)(seconds * 10_000_000);

    /// <summary>SPS + PPS (Annex B), nodig om vanaf een willekeurig keyframe te kunnen decoderen.</summary>
    public byte[]? SequenceHeader { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int FpsNum { get; set; } = 60;
    public int FpsDen { get; set; } = 1;
    public int AudioRate { get; private set; }
    public int AudioChannels { get; private set; }

    public long VideoBytes { get; private set; }

    public void AddVideo(EncodedFrame f)
    {
        lock (_lock)
        {
            if (_video.Count > 0 && f.Time <= _video[^1].Time) return; // klok-rare volgorde: overslaan
            _video.Add(f);
            VideoBytes += f.Data.Length;
            long cutoff = f.Time - _capacity;
            // Weggooien tot aan het laatste keyframe dat nog vóór de grens ligt.
            int drop = 0;
            for (int i = 1; i < _video.Count && _video[i].Time <= cutoff; i++)
                if (_video[i].Key) drop = i;
            if (drop > 0)
            {
                for (int i = 0; i < drop; i++) VideoBytes -= _video[i].Data.Length;
                _video.RemoveRange(0, drop);
            }
        }
    }

    public void AddAudio(long time, float[] samples, int rate, int channels)
    {
        lock (_lock)
        {
            if (rate != AudioRate || channels != AudioChannels) { _audio.Clear(); AudioRate = rate; AudioChannels = channels; }
            _audio.AddLast(new AudioChunk(time, samples));
            long cutoff = time - _capacity;
            while (_audio.First != null && _audio.First.Value.Time < cutoff) _audio.RemoveFirst();
        }
    }

    /// <summary>Alles wissen (andere stand, kaart weg).</summary>
    public void ClearVideo()
    {
        lock (_lock) { _video.Clear(); VideoBytes = 0; SequenceHeader = null; }
    }

    public long? LatestVideoTime
    {
        get { lock (_lock) return _video.Count > 0 ? _video[^1].Time : null; }
    }

    public long? OldestVideoTime
    {
        get { lock (_lock) return _video.Count > 0 ? _video[0].Time : null; }
    }

    /// <summary>Frames van het laatste keyframe op of vóór <paramref name="from"/> tot en met <paramref name="to"/>.</summary>
    public List<EncodedFrame> GetVideo(long from, long to)
    {
        lock (_lock)
        {
            int start = -1;
            for (int i = 0; i < _video.Count && _video[i].Time <= from; i++)
                if (_video[i].Key) start = i;
            if (start < 0) start = _video.FindIndex(f => f.Key); // te weinig geschiedenis: eerste keyframe
            if (start < 0) return [];
            var list = new List<EncodedFrame>();
            for (int i = start; i < _video.Count && _video[i].Time <= to; i++) list.Add(_video[i]);
            return list;
        }
    }

    /// <summary>Geluid van <paramref name="from"/> tot <paramref name="to"/> als één interleaved float-array.</summary>
    public float[] GetAudio(long from, long to, out int rate, out int channels)
    {
        lock (_lock)
        {
            rate = AudioRate; channels = AudioChannels;
            if (rate == 0 || channels == 0 || _audio.Count == 0) return [];
            long frames = (to - from) * rate / 10_000_000;
            var result = new float[Math.Max(0, frames) * channels];
            // De tijdstempels van de stukken schommelen een paar ms (callback-jitter). Daarom alleen het eerste
            // stuk op tijd uitlijnen en de rest er naadloos achter plakken: geen klikjes door gaten of overlap.
            long pos = -1;
            foreach (var c in _audio)
            {
                int cframes = c.Samples.Length / channels;
                if (pos < 0)
                {
                    long offset = (c.Time - from) * rate / 10_000_000;
                    if (offset + cframes <= 0) continue;
                    pos = offset;
                }
                int srcStart = (int)Math.Max(0, -pos);
                int dstStart = (int)Math.Max(0, pos);
                int n = (int)Math.Min(cframes - srcStart, frames - dstStart);
                if (n > 0) Array.Copy(c.Samples, srcStart * channels, result, dstStart * channels, n * channels);
                pos += cframes;
                if (pos >= frames) break;
            }
            return result;
        }
    }
}
