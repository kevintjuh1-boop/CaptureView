using System.Diagnostics;

namespace CaptureView;

/// <summary>
/// Tijdelijke meting voor A/V-sync (alleen met CAPTUREVIEW_SYNC=1): logt wanneer een witte flits
/// binnenkomt in het beeld en wanneer een piep binnenkomt in het geluid, met dezelfde klok.
/// </summary>
static class SyncProbe
{
    public static readonly bool Enabled = Environment.GetEnvironmentVariable("CAPTUREVIEW_SYNC") == "1";
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static int _prevLuma = -1;
    static bool _flashOn;
    static bool _beepOn;
    static double _lastBeepMs = -1000;

    public static double NowMs => Clock.Elapsed.TotalMilliseconds;

    public static unsafe void Frame(IntPtr data, int pitch, int width, int height, int step)
    {
        long sum = 0; int n = 0;
        byte* p = (byte*)data;
        // Midden van het beeld (waar sync-testvideo's hun flits of klok tonen).
        for (int y = height * 3 / 10; y < height * 7 / 10; y += height / 40)
            for (int x = width * 4 / 10; x < width * 6 / 10; x += width / 60)
            { sum += p[(long)y * pitch + x * step]; n++; }
        int luma = (int)(sum / Math.Max(n, 1));
        if (_prevLuma >= 0 && luma - _prevLuma > 30) Log.Write($"SYNC flits {NowMs:0.0} luma {_prevLuma}->{luma}");
        _prevLuma = luma;
    }

    public static void Audio(ReadOnlySpan<float> samples, int channels, int rate, double bufferedMs)
    {
        double now = NowMs;
        int frames = samples.Length / channels;
        for (int i = 0; i < frames; i++)
        {
            float a = Math.Abs(samples[i * channels]);
            if (!_beepOn && a > 0.2f && now - _lastBeepMs > 300)
            {
                _beepOn = true;
                double onset = now - (frames - i) * 1000.0 / rate;
                _lastBeepMs = now;
                Log.Write($"SYNC piep {onset:0.0} buffer {bufferedMs:0} ms");
                return;
            }
        }
        if (_beepOn && now - _lastBeepMs > 200)
        {
            float peak = 0;
            foreach (var s in samples) peak = Math.Max(peak, Math.Abs(s));
            if (peak < 0.05f) _beepOn = false;
        }
    }
}
