using NAudio.Wave;

namespace CaptureView;

/// <summary>
/// Zit tussen het live geluid en de volumeregeling. Normaal geeft hij live ongewijzigd door (één
/// vermenigvuldiging met 1). Tijdens een herhaling vervaagt live kort naar stil en speelt het geluid uit
/// de buffer op lagere snelheid (lineair geïnterpoleerd, dus ook lager van toon) en wat zachter.
/// </summary>
sealed class ReplayMixer : ISampleProvider
{
    sealed class Clip
    {
        public required float[] Data;
        public required int Channels;
        public double Pos;      // in frames van de clip
        public double Step;     // clip-frames per uitvoer-frame
        public float Gain;
        public float Target;
        public float GainStep;
        public int Rate;
        public double Speed;
        public bool Hold;       // clipspeler: aan het eind stil blijven staan (terugspoelen kan nog)
        public volatile bool Paused;
    }

    readonly ISampleProvider _live;
    volatile Clip? _clip;
    float _liveGain = 1f, _liveTarget = 1f, _liveStep;

    public ReplayMixer(ISampleProvider live) => _live = live;
    public WaveFormat WaveFormat => _live.WaveFormat;

    float StepFor(double seconds) => (float)(1.0 / Math.Max(1, WaveFormat.SampleRate * seconds));

    public void Start(float[] data, int rate, int channels, double speed, float gain, bool hold = false)
    {
        _liveTarget = 0f; _liveStep = StepFor(0.12);
        _clip = data.Length == 0 || channels != WaveFormat.Channels ? null : new Clip
        {
            Data = data, Channels = channels, Pos = 0,
            Step = speed * rate / WaveFormat.SampleRate,
            Rate = rate, Speed = speed, Hold = hold,
            Gain = 0f, Target = gain, GainStep = StepFor(0.06),
        };
    }

    /// <summary>Clipspeler: pauzeren, naar een tijd springen (s), snelheid.</summary>
    public void SetPaused(bool p) { var c = _clip; if (c != null) c.Paused = p; }
    public void Seek(double seconds) { var c = _clip; if (c != null) c.Pos = Math.Clamp(seconds * c.Rate, 0, Math.Max(0, c.Data.Length / c.Channels - 2)); }
    public void SetSpeed(double speed) { var c = _clip; if (c != null) { c.Speed = speed; c.Step = speed * c.Rate / WaveFormat.SampleRate; } }

    public void Stop()
    {
        var c = _clip;
        if (c != null) { c.Target = 0f; c.GainStep = StepFor(0.2); }
        _liveTarget = 1f; _liveStep = StepFor(0.35);
    }

    public int Read(Span<float> buffer)
    {
        int n = _live.Read(buffer);
        int ch = WaveFormat.Channels;
        var clip = _clip;
        if (clip == null && _liveGain == 1f && _liveTarget == 1f) return n; // normale stand: niets doen

        float g = _liveGain, target = _liveTarget, step = _liveStep;
        for (int i = 0; i < n; i += ch)
        {
            if (g < target) g = Math.Min(target, g + step); else if (g > target) g = Math.Max(target, g - step);
            for (int c = 0; c < ch; c++) buffer[i + c] *= g;
        }
        _liveGain = g;

        if (clip != null)
        {
            var d = clip.Data;
            int frames = d.Length / clip.Channels;
            if (clip.Paused) return n;
            for (int i = 0; i < n; i += ch)
            {
                int f = (int)clip.Pos;
                if (f + 1 >= frames) { if (!clip.Hold) _clip = null; break; }
                float t = (float)(clip.Pos - f);
                if (clip.Gain < clip.Target) clip.Gain = Math.Min(clip.Target, clip.Gain + clip.GainStep);
                else if (clip.Gain > clip.Target) clip.Gain = Math.Max(clip.Target, clip.Gain - clip.GainStep);
                for (int c = 0; c < ch; c++)
                {
                    float a = d[f * ch + c], b = d[(f + 1) * ch + c];
                    buffer[i + c] += (a + (b - a) * t) * clip.Gain;
                }
                clip.Pos += clip.Step;
                if (clip.Target == 0f && clip.Gain == 0f) { _clip = null; break; }
            }
        }
        return n;
    }
}
