using Vortice.MediaFoundation;

namespace CaptureView;

/// <summary>
/// Decodeert H.264 uit de ringbuffer met de Microsoft H.264-decoder (synchrone MFT, op de CPU).
/// Draait alleen tijdens een herhaling. Let op: de uitvoer is uitgelijnd op 16 regels
/// (1080 wordt 1088), dus het UV-vlak begint op pitch × <see cref="PlaneHeight"/>.
/// </summary>
public sealed class H264Decoder : IDisposable
{
    readonly IMFTransform _mft;
    int _outSize;
    public int Width { get; }
    public int Height { get; }
    public int Pitch { get; private set; }
    public int PlaneHeight { get; private set; }

    public H264Decoder(int w, int h, int fpsNum, int fpsDen)
    {
        Width = w; Height = h;
        _mft = MfExtra.CreateTransform(MfExtra.MsH264Decoder);
        try
        {
            using (var attrs = _mft.Attributes) attrs.Set(MfGuids.LOW_LATENCY, 1u);
        }
        catch { }
        MfExtra.CodecSet(_mft.NativePointer, MfExtra.AVLowLatencyMode, 1, asBool: true);

        using (var inType = MediaFactory.MFCreateMediaType())
        {
            inType.Set(MfGuids.MT_MAJOR_TYPE, MfGuids.MediaType_Video);
            inType.Set(MfGuids.MT_SUBTYPE, MfExtra.H264);
            inType.Set(MfGuids.MT_FRAME_SIZE, MfGuids.Pack(w, h));
            inType.Set(MfGuids.MT_FRAME_RATE, MfGuids.Pack(fpsNum, fpsDen));
            inType.Set(MfGuids.MT_INTERLACE_MODE, 2u);
            _mft.SetInputType(0, inType, 0);
        }
        SetNv12Output();
        _mft.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
        _mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
    }

    void SetNv12Output()
    {
        for (int i = 0; ; i++)
        {
            IMFMediaType t;
            try { t = _mft.GetOutputAvailableType(0, i); }
            catch { throw new InvalidOperationException("De H.264-decoder biedt geen NV12 aan."); }
            using (t)
            {
                if (t.GetGUID(MfGuids.MT_SUBTYPE) != MfGuids.NV12) continue;
                _mft.SetOutputType(0, t, 0);
                var (fw, fh) = MfGuids.Unpack(t.GetUInt64(MfGuids.MT_FRAME_SIZE));
                int stride = fw;
                try { stride = (int)t.GetUInt32(MfGuids.MT_DEFAULT_STRIDE); } catch { }
                Pitch = Math.Abs(stride) > 0 ? Math.Abs(stride) : fw;
                PlaneHeight = Math.Max(fh, Height);
                _outSize = Math.Max(_mft.GetOutputStreamInfo(0).Size, Pitch * PlaneHeight * 3 / 2);
                return;
            }
        }
    }

    /// <summary>Eén gecodeerd frame aanbieden (eventueel met SPS/PPS ervoor).</summary>
    public void Feed(byte[] data, long time, long duration)
    {
        using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out IntPtr p, out _, out _);
        System.Runtime.InteropServices.Marshal.Copy(data, 0, p, data.Length);
        buffer.Unlock();
        buffer.CurrentLength = data.Length;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = duration;
        _mft.ProcessInput(0, sample, 0);
    }

    /// <summary>Volgende gedecodeerde frame, of null als de decoder meer invoer nodig heeft.</summary>
    public IMFSample? TryGetOutput()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var own = MediaFactory.MFCreateSample();
            using (var b = MediaFactory.MFCreateMemoryBuffer(_outSize)) own.AddBuffer(b);
            var odb = new OutputDataBuffer { StreamID = 0, Sample = own };
            var hr = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref odb, out _);
            odb.Events?.Dispose();
            if (hr.Success) return own;
            own.Dispose();
            if (hr.Code == MfExtra.E_STREAM_CHANGE) { SetNv12Output(); continue; }
            if (hr.Code == MfExtra.E_NEED_MORE_INPUT) return null;
            hr.CheckError();
        }
        return null;
    }

    public void Dispose()
    {
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndStreaming, UIntPtr.Zero); } catch { }
        _mft.Dispose();
    }
}
