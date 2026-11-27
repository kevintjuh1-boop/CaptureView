using System.Collections.Concurrent;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;

namespace CaptureView;

/// <summary>
/// Codeert het live beeld naar H.264 met de hardware-encoder van de videokaart (NVENC via de
/// asynchrone Media Foundation-MFT) en stopt de frames in de <see cref="ReplayBuffer"/>.
/// Het frame blijft op de GPU: de renderer kopieert zijn uploadtexture naar een eigen pooltexture
/// (een GPU-kopie, microseconden) en de encoder leest die zelf. De capture-thread wacht nergens op.
/// </summary>
public sealed class H264Encoder : IDisposable
{
    const int PoolSize = 8;
    readonly IMFTransform _mft;
    readonly IMFMediaEventGenerator _events;
    readonly IMFDXGIDeviceManager _manager;
    readonly ID3D11Texture2D[] _pool = new ID3D11Texture2D[PoolSize];
    readonly BlockingCollection<(int idx, long time)> _queue = new(new ConcurrentQueue<(int, long)>(), 4);
    readonly ReplayBuffer _ring;
    readonly Thread _thread;
    readonly long _frameDuration;
    readonly bool _providesSamples;
    readonly int _outSize;
    volatile bool _stop;
    int _poolIndex;
    long _frames, _dropped, _keys, _bytes;
    readonly System.Diagnostics.Stopwatch _stats = System.Diagnostics.Stopwatch.StartNew();

    public string Name { get; }
    public int Width { get; }
    public int Height { get; }

    H264Encoder(IMFTransform mft, string name, IMFDXGIDeviceManager manager, ID3D11Device device, int w, int h, int fpsNum, int fpsDen, ReplayBuffer ring, int bitrate)
    {
        _mft = mft; Name = name; _manager = manager; _ring = ring; Width = w; Height = h;
        _frameDuration = 10_000_000L * fpsDen / Math.Max(1, fpsNum);
        int gop = Math.Max(1, (int)Math.Round((double)fpsNum / fpsDen)); // ongeveer 1 s

        mft.ProcessMessage(TMessageType.MessageSetD3DManager, (UIntPtr)(ulong)manager.NativePointer);

        IntPtr unk = mft.NativePointer;
        int r1 = MfExtra.CodecSet(unk, MfExtra.AVEncCommonRateControlMode, 0);       // CBR
        int r2 = MfExtra.CodecSet(unk, MfExtra.AVEncCommonMeanBitRate, (uint)bitrate);
        int r3 = MfExtra.CodecSet(unk, MfExtra.AVEncMPVGOPSize, (uint)gop);
        int r4 = MfExtra.CodecSet(unk, MfExtra.AVEncMPVDefaultBPictureCount, 0);
        int r5 = MfExtra.CodecSet(unk, MfExtra.AVLowLatencyMode, 1, asBool: true);
        Log.Write($"encoder codecapi: rc=0x{r1:X} br=0x{r2:X} gop=0x{r3:X} b=0x{r4:X} ll=0x{r5:X}");

        using (var outType = MediaFactory.MFCreateMediaType())
        {
            outType.Set(MfGuids.MT_MAJOR_TYPE, MfGuids.MediaType_Video);
            outType.Set(MfGuids.MT_SUBTYPE, MfExtra.H264);
            outType.Set(MfExtra.MT_AVG_BITRATE, (uint)bitrate);
            outType.Set(MfGuids.MT_FRAME_SIZE, MfGuids.Pack(w, h));
            outType.Set(MfGuids.MT_FRAME_RATE, MfGuids.Pack(fpsNum, fpsDen));
            outType.Set(MfGuids.MT_INTERLACE_MODE, 2u);
            outType.Set(MfExtra.MT_PIXEL_ASPECT_RATIO, MfGuids.Pack(1, 1));
            outType.Set(MfExtra.MT_MPEG2_PROFILE, 100u); // High
            outType.Set(MfExtra.MT_MAX_KEYFRAME_SPACING, (uint)gop);
            mft.SetOutputType(0, outType, 0);
        }
        using (var inType = MediaFactory.MFCreateMediaType())
        {
            inType.Set(MfGuids.MT_MAJOR_TYPE, MfGuids.MediaType_Video);
            inType.Set(MfGuids.MT_SUBTYPE, MfGuids.NV12);
            inType.Set(MfGuids.MT_FRAME_SIZE, MfGuids.Pack(w, h));
            inType.Set(MfGuids.MT_FRAME_RATE, MfGuids.Pack(fpsNum, fpsDen));
            inType.Set(MfGuids.MT_INTERLACE_MODE, 2u);
            inType.Set(MfExtra.MT_PIXEL_ASPECT_RATIO, MfGuids.Pack(1, 1));
            mft.SetInputType(0, inType, 0);
        }
        // Sommige instellingen pakt de driver pas na het zetten van de typen.
        MfExtra.CodecSet(unk, MfExtra.AVEncMPVGOPSize, (uint)gop);
        MfExtra.CodecSet(unk, MfExtra.AVEncMPVDefaultBPictureCount, 0);

        var info = mft.GetOutputStreamInfo(0);
        _providesSamples = (info.Flags & 0x300) != 0; // PROVIDES_SAMPLES | CAN_PROVIDE_SAMPLES
        _outSize = Math.Max(info.Size, w * h);

        for (int i = 0; i < PoolSize; i++)
            _pool[i] = device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = Format.NV12,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = PoolBind, CPUAccessFlags = CpuAccessFlags.None,
            });

        _events = mft.QueryInterface<IMFMediaEventGenerator>();
        mft.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
        mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
        _thread = new Thread(Run) { IsBackground = true, Name = "Encoder", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    static BindFlags PoolBind = BindFlags.ShaderResource;

    /// <summary>Zoekt de hardware-H.264-encoder van de videokaart. Null als die er niet is (dan geen herhaling).</summary>
    public static H264Encoder? TryCreate(ID3D11Device device, int w, int h, int fpsNum, int fpsDen, ReplayBuffer ring, int bitrate)
    {
        IMFDXGIDeviceManager? manager = null;
        try
        {
            manager = MediaFactory.MFCreateDXGIDeviceManager();
            manager.ResetDevice(device).CheckError();

            var input = new RegisterTypeInfo { GuidMajorType = MfGuids.MediaType_Video, GuidSubtype = MfGuids.NV12 };
            var output = new RegisterTypeInfo { GuidMajorType = MfGuids.MediaType_Video, GuidSubtype = MfExtra.H264 };
            using var list = MediaFactory.MFTEnumEx(MfExtra.CategoryVideoEncoder, 0x4 | 0x40 /*HARDWARE|SORTANDFILTER*/, input, output);
            foreach (var act in list)
            {
                string name = "";
                try { name = act.GetAllocatedString(MfExtra.MFT_FRIENDLY_NAME) ?? ""; } catch { }
                // Probeer een paar bind-vlaggen voor de pooltextures: drivers verschillen hierin.
                foreach (var bind in new[] { BindFlags.ShaderResource | BindFlags.RenderTarget, BindFlags.ShaderResource, BindFlags.RenderTarget, BindFlags.None })
                {
                    IMFTransform? mft = null;
                    try
                    {
                        mft = act.ActivateObject<IMFTransform>();
                        using (var attrs = mft.Attributes)
                        {
                            attrs.Set(MfExtra.TRANSFORM_ASYNC_UNLOCK, 1u);
                            attrs.Set(MfGuids.LOW_LATENCY, 1u);
                        }
                        PoolBind = bind;
                        var enc = new H264Encoder(mft, name, manager, device, w, h, fpsNum, fpsDen, ring, bitrate);
                        Log.Write($"Encoder: {name}, {w}x{h}@{fpsNum}/{fpsDen}, {bitrate / 1_000_000} Mbit/s, pool bind={bind}");
                        act.Dispose();
                        return enc;
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"Encoder {name} (bind={bind}) mislukt: {ex.Message.Split('\n')[0]}");
                        try { act.ShutdownObject(); } catch { }
                        mft?.Dispose();
                        if (ex is not SharpGenException) break;
                    }
                }
                act.Dispose();
            }
            Log.Write("Geen hardware-H.264-encoder gevonden: 'Nog een keer' staat uit.");
        }
        catch (Exception ex)
        {
            Log.Write("Encoder starten mislukt: " + ex.Message);
        }
        manager?.Dispose();
        return null;
    }

    /// <summary>
    /// Vanuit de renderer (onder zijn lock): kopieer het zojuist geüploade frame naar de pool en zet het in de rij.
    /// Loopt de encoder achter, dan valt dit frame weg in plaats van dat het live beeld wacht.
    /// </summary>
    public void Submit(ID3D11DeviceContext ctx, ID3D11Texture2D source, long time)
    {
        if (_stop) return;
        if (_queue.Count >= 3) { _dropped++; return; }
        int idx = _poolIndex;
        _poolIndex = (_poolIndex + 1) % PoolSize;
        ctx.CopyResource(_pool[idx], source);
        if (!_queue.TryAdd((idx, time))) _dropped++;
    }

    void Run()
    {
        try
        {
            while (!_stop)
            {
                IMFMediaEvent ev;
                try { ev = _events.GetEvent(0); }
                catch (SharpGenException) when (_stop) { break; }
                using (ev)
                {
                    int type = (int)ev.EventType;
                    if (type == MfExtra.METransformNeedInput) FeedOne();
                    else if (type == MfExtra.METransformHaveOutput) DrainOne();
                    else if (type == MfExtra.METransformDrainComplete) break;
                }
            }
        }
        catch (Exception ex) when (!_stop)
        {
            Log.Write("Encoder gestopt: " + ex.Message.Split('\n')[0]);
        }
    }

    void FeedOne()
    {
        (int idx, long time) item;
        try
        {
            if (!_queue.TryTake(out item, Timeout.Infinite, _cts.Token)) return;
        }
        catch (OperationCanceledException) { return; }

        using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, _pool[item.idx], 0, false);
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = item.time;
        sample.SampleDuration = _frameDuration;
        _mft.ProcessInput(0, sample, 0);
    }

    readonly CancellationTokenSource _cts = new();

    void DrainOne()
    {
        IMFSample? own = null;
        if (!_providesSamples)
        {
            own = MediaFactory.MFCreateSample();
            using var b = MediaFactory.MFCreateMemoryBuffer(_outSize);
            own.AddBuffer(b);
        }
        var odb = new OutputDataBuffer { StreamID = 0, Sample = own! };
        var hr = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref odb, out _);
        try
        {
            if (hr.Code == MfExtra.E_STREAM_CHANGE)
            {
                using var t = _mft.GetOutputAvailableType(0, 0);
                _mft.SetOutputType(0, t, 0);
                return;
            }
            var s = own ?? odb.Sample;
            if (hr.Failure || s == null) return;
            long time = s.SampleTime;
            bool key = false;
            try { key = s.GetUInt32(MfExtra.SampleCleanPoint) != 0; } catch { }
            byte[] data;
            using (var buf = s.ConvertToContiguousBuffer())
            {
                buf.Lock(out IntPtr p, out _, out int len);
                try { data = new byte[len]; System.Runtime.InteropServices.Marshal.Copy(p, data, 0, len); }
                finally { buf.Unlock(); }
            }
            if (data.Length == 0) return;
            if (!key) key = MfExtra.Nals(data).Any(n => n.type == 5);
            if (key && _ring.SequenceHeader == null) CaptureSequenceHeader(data);
            _ring.AddVideo(new EncodedFrame(time, key, data));

            _frames++; _bytes += data.Length; if (key) _keys++;
            if (_stats.ElapsedMilliseconds >= 30000)
            {
                double secs = _stats.Elapsed.TotalSeconds;
                Log.Write($"encoder {_frames / secs:0.0} fps, {_bytes * 8 / secs / 1e6:0.0} Mbit/s, {_keys} keyframes, {_dropped} overgeslagen, buffer {_ring.VideoBytes / 1e6:0.0} MB");
                _frames = _bytes = _keys = _dropped = 0;
                _stats.Restart();
            }
        }
        finally
        {
            if (own == null) odb.Sample?.Dispose(); // anders is het dezelfde COM-pointer als 'own'
            own?.Dispose();
            odb.Events?.Dispose();
        }
    }

    void CaptureSequenceHeader(byte[] keyframe)
    {
        byte[]? header = null;
        try
        {
            using var t = _mft.GetOutputCurrentType(0);
            header = t.GetBlob(MfExtra.MT_MPEG_SEQUENCE_HEADER);
        }
        catch { }
        if (header == null || header.Length == 0)
        {
            var ms = new MemoryStream();
            foreach (var (type, start, length) in MfExtra.Nals(keyframe))
                if (type is 7 or 8) ms.Write(keyframe, start, length);
            header = ms.ToArray();
        }
        if (header.Length > 0)
        {
            _ring.SequenceHeader = header;
            Log.Write($"encoder SPS/PPS: {header.Length} bytes");
        }
    }

    public void Dispose()
    {
        _stop = true;
        _cts.Cancel();
        try { MediaFactory.MFShutdownObject(_mft); } catch { }
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero); } catch { }
        _thread.Join(1000);
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndStreaming, UIntPtr.Zero); } catch { }
        try { _events.Dispose(); } catch { }
        try { _mft.Dispose(); } catch { }
        foreach (var t in _pool) t?.Dispose();
        try { _manager.Dispose(); } catch { }
    }
}
