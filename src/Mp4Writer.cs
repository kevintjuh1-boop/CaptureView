using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace CaptureView;

/// <summary>
/// Schrijft een stuk uit de ringbuffer als mp4: het H.264 gaat er ongewijzigd in (geen her-codering,
/// SPS/PPS via MF_MT_MPEG_SEQUENCE_HEADER), het geluid wordt 16-bit PCM en dan AAC (192 kbit/s).
/// </summary>
static class Mp4Writer
{
    public static void Write(string path, IReadOnlyList<EncodedFrame> frames, byte[] sequenceHeader, int width, int height,
        int fpsNum, int fpsDen, float[] audio, int rate, int channels)
    {
        if (frames.Count == 0) throw new ArgumentException("geen frames");
        long baseTime = frames[0].Time;
        long frameDur = 10_000_000L * fpsDen / Math.Max(1, fpsNum);
        long bytes = frames.Sum(f => (long)f.Data.Length);
        double secs = Math.Max(0.1, (frames[^1].Time - baseTime + frameDur) / 1e7);

        MediaFactory.MFStartup(true).CheckError();
        IMFSinkWriter? writer = null;
        try
        {
            using (var attrs = MediaFactory.MFCreateAttributes(2))
            {
                attrs.Set(MfExtra.SINK_WRITER_DISABLE_THROTTLING, 1u);
                attrs.Set(MfExtra.TRANSCODE_CONTAINERTYPE, MfExtra.TRANSCODE_CONTAINERTYPE_MPEG4);
                writer = MediaFactory.MFCreateSinkWriterFromURL(path, null!, attrs);
            }

            int v;
            using (var vt = MediaFactory.MFCreateMediaType())
            {
                vt.Set(MfGuids.MT_MAJOR_TYPE, MfGuids.MediaType_Video);
                vt.Set(MfGuids.MT_SUBTYPE, MfExtra.H264);
                vt.Set(MfGuids.MT_FRAME_SIZE, MfGuids.Pack(width, height));
                vt.Set(MfGuids.MT_FRAME_RATE, MfGuids.Pack(fpsNum, fpsDen));
                vt.Set(MfGuids.MT_INTERLACE_MODE, 2u);
                vt.Set(MfExtra.MT_PIXEL_ASPECT_RATIO, MfGuids.Pack(1, 1));
                vt.Set(MfExtra.MT_AVG_BITRATE, (uint)(bytes * 8 / secs));
                vt.SetBlob(MfExtra.MT_MPEG_SEQUENCE_HEADER, sequenceHeader);
                v = writer.AddStream(vt);
                writer.SetInputMediaType(v, vt, null!);
            }

            int a = -1;
            bool hasAudio = audio.Length >= channels * 1024 && rate is 44100 or 48000 && channels is 1 or 2;
            if (hasAudio)
            {
                using var aac = MediaFactory.MFCreateMediaType();
                aac.Set(MfGuids.MT_MAJOR_TYPE, MfExtra.MediaType_Audio);
                aac.Set(MfGuids.MT_SUBTYPE, MfExtra.AudioAac);
                aac.Set(MfExtra.MT_AUDIO_SAMPLES_PER_SECOND, (uint)rate);
                aac.Set(MfExtra.MT_AUDIO_NUM_CHANNELS, (uint)channels);
                aac.Set(MfExtra.MT_AUDIO_BITS_PER_SAMPLE, 16u);
                aac.Set(MfExtra.MT_AUDIO_AVG_BYTES_PER_SECOND, 24000u);
                aac.Set(MfExtra.MT_AAC_PAYLOAD_TYPE, 0u);
                a = writer.AddStream(aac);

                using var pcm = MediaFactory.MFCreateMediaType();
                pcm.Set(MfGuids.MT_MAJOR_TYPE, MfExtra.MediaType_Audio);
                pcm.Set(MfGuids.MT_SUBTYPE, MfExtra.AudioPcm);
                pcm.Set(MfExtra.MT_AUDIO_SAMPLES_PER_SECOND, (uint)rate);
                pcm.Set(MfExtra.MT_AUDIO_NUM_CHANNELS, (uint)channels);
                pcm.Set(MfExtra.MT_AUDIO_BITS_PER_SAMPLE, 16u);
                pcm.Set(MfExtra.MT_AUDIO_BLOCK_ALIGNMENT, (uint)(2 * channels));
                pcm.Set(MfExtra.MT_AUDIO_AVG_BYTES_PER_SECOND, (uint)(2 * channels * rate));
                writer.SetInputMediaType(a, pcm, null!);
            }

            writer.BeginWriting();

            // Video en geluid om en om schrijven, op tijdsvolgorde: zo hoeft de muxer niets op te sparen.
            int audioFrames = audio.Length / Math.Max(1, channels);
            int chunk = rate / 10; // 100 ms per sample
            int ai = 0, vi = 0;
            while (vi < frames.Count || (hasAudio && ai < audioFrames))
            {
                long vTime = vi < frames.Count ? frames[vi].Time - baseTime : long.MaxValue;
                long aTime = hasAudio && ai < audioFrames ? (long)ai * 10_000_000 / rate : long.MaxValue;
                if (vTime <= aTime)
                {
                    var f = frames[vi++];
                    WriteSample(writer, v, f.Data, vTime, frameDur, f.Key);
                }
                else
                {
                    int n = Math.Min(chunk, audioFrames - ai);
                    var pcm = new byte[n * channels * 2];
                    var dst = MemoryMarshal.Cast<byte, short>(pcm.AsSpan());
                    for (int i = 0; i < n * channels; i++)
                        dst[i] = (short)Math.Clamp((int)(audio[ai * channels + i] * 32767f), short.MinValue, short.MaxValue);
                    WriteSample(writer, a, pcm, aTime, (long)n * 10_000_000 / rate, false);
                    ai += n;
                }
            }
            writer.Finalize();
        }
        finally
        {
            writer?.Dispose();
            MediaFactory.MFShutdown();
        }
    }

    static void WriteSample(IMFSinkWriter writer, int stream, byte[] data, long time, long duration, bool key)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out IntPtr p, out _, out _);
        Marshal.Copy(data, 0, p, data.Length);
        buffer.Unlock();
        buffer.CurrentLength = data.Length;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = duration;
        if (key) sample.Set(MfExtra.SampleCleanPoint, 1u);
        writer.WriteSample(stream, sample);
    }
}
