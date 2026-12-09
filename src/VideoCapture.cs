using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace CaptureView;

/// <summary>
/// Leest de capture-kaart via Media Foundation, asynchroon: elk frame komt binnen via een callback
/// en gaat direct door naar de renderer (geen wachtrij). Omdat niets blokkeert, kan de verbinding
/// altijd meteen opnieuw worden opgezet: bij een andere stand, of als de kaart wegvalt.
/// </summary>
public sealed class VideoCapture : IDisposable
{
    const int FirstVideoStream = unchecked((int)0xFFFFFFFC);
    const int AllStreams = unchecked((int)0xFFFFFFFE);

    readonly VideoRenderer _renderer;
    readonly Func<string> _deviceMatch;
    readonly Thread _thread;
    readonly AutoResetEvent _wake = new(false);
    volatile bool _stop;
    volatile string _requestedModeKey;
    volatile bool _restartRequested;

    public event Action<CaptureStatus>? StatusChanged;
    public event Action<string, IReadOnlyList<VideoMode>>? ModesChanged;
    /// <summary>Elk frame ná het tonen (capture-thread; moet snel terugkeren).</summary>
    public event Action<IntPtr, int, int, int, PixelLayout>? FrameTap;

    public CaptureStatus Status { get; private set; } = new() { State = CaptureState.Searching };

    public VideoCapture(VideoRenderer renderer, Func<string> deviceMatch, string modeKey)
    {
        _renderer = renderer;
        _deviceMatch = deviceMatch;
        _requestedModeKey = modeKey;
        _thread = new Thread(Run) { IsBackground = true, Name = "Capture" };
        _thread.Start();
    }

    /// <summary>Kies een andere stand ("auto" of een <see cref="VideoMode.Key"/>).</summary>
    public void SetMode(string key)
    {
        _requestedModeKey = key;
        Reconnect();
    }

    /// <summary>Verbinding opnieuw opzetten.</summary>
    public void Reconnect()
    {
        _restartRequested = true;
        _wake.Set();
    }

    long _lastFrameTicks;
    double _measuredFps;

    /// <summary>Tijd sinds het laatste frame (MaxValue als er nog geen frame was).</summary>
    public TimeSpan SinceLastFrame
    {
        get
        {
            long t = Interlocked.Read(ref _lastFrameTicks);
            return t == 0 ? TimeSpan.MaxValue : Stopwatch.GetElapsedTime(t);
        }
    }

    public double MeasuredFps => SinceLastFrame.TotalMilliseconds > 1500 ? 0 : _measuredFps;

    void SetStatus(CaptureStatus s)
    {
        Status = s;
        StatusChanged?.Invoke(s);
    }

    // ---------- hoofdlus: verbinden, wachten, opnieuw verbinden ----------

    void Run()
    {
        MediaFactory.MFStartup(true).CheckError();
        try
        {
            while (!_stop)
            {
                _restartRequested = false;
                Session? session = null;
                string? error = null;
                try
                {
                    session = OpenSession();
                    if (session != null) error = session.WaitUntilEnded(this);
                }
                catch (Exception ex) when (!_stop)
                {
                    error = Describe(ex);
                }
                finally
                {
                    session?.Close();
                }
                if (_stop) break;

                if (error != null)
                {
                    Log.Write($"Fout: {error}");
                    bool busy = error.Contains("0xC00D3704") || error.Contains("0xC00D3EA3") || error.Contains("0x80070020");
                    SetStatus(new CaptureStatus
                    {
                        State = busy ? CaptureState.Busy : CaptureState.Error,
                        DeviceName = Status.DeviceName,
                        Message = busy ? "De kaart is in gebruik door een ander programma (OBS?)" : "Verbinding verbroken, opnieuw proberen…",
                    });
                }
                if (!_restartRequested)
                {
                    _renderer.ShowBlack();
                    Interlocked.Exchange(ref _lastFrameTicks, 0);
                    _wake.WaitOne(1000); // elke seconde opnieuw proberen
                }
            }
        }
        finally
        {
            MediaFactory.MFShutdown();
        }
    }

    static string Describe(Exception ex)
    {
        uint hr = ex is SharpGenException sg ? (uint)sg.HResult : (uint)ex.HResult;
        return $"0x{hr:X8} {ex.Message.Split('\n')[0].Trim()}";
    }

    // ---------- apparaten ----------

    [DllImport("mf.dll", EntryPoint = "MFEnumDeviceSources")]
    static extern int MFEnumDeviceSourcesNative(IntPtr attributes, out IntPtr activates, out uint count);

    static List<(string name, string link)> EnumerateDevices()
    {
        var list = new List<(string, string)>();
        using var attrs = MediaFactory.MFCreateAttributes(1);
        attrs.Set(MfGuids.DEVSOURCE_SOURCE_TYPE, MfGuids.DEVSOURCE_VIDCAP);
        Marshal.ThrowExceptionForHR(MFEnumDeviceSourcesNative(attrs.NativePointer, out IntPtr array, out uint count));
        try
        {
            for (int i = 0; i < count; i++)
            {
                IntPtr p = Marshal.ReadIntPtr(array, i * IntPtr.Size);
                using var act = new IMFActivate(p);
                list.Add((act.GetAllocatedString(MfGuids.DEVSOURCE_FRIENDLY_NAME) ?? "",
                          act.GetAllocatedString(MfGuids.DEVSOURCE_SYMBOLIC_LINK) ?? ""));
            }
        }
        finally { Marshal.FreeCoTaskMem(array); }
        return list;
    }

    /// <summary>Namen van alle videobronnen die Windows kent (voor de keuzelijst).</summary>
    public static List<string> ListDevices()
    {
        try
        {
            var names = EnumerateDevices().Select(d => d.name).Where(n => n.Length > 0).Distinct().ToList();
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names;
        }
        catch (Exception ex) { Log.Write("Videobronnen opsommen mislukt: " + ex.Message); return []; }
    }

    static readonly string[] CaptureHints = ["capture", "usb3 video", "hdmi", "c1-1", "cam link", "elgato", "hd60", "4k60", "avermedia", "uvc"];

    Session? OpenSession()
    {
        SetStatus(new CaptureStatus { State = CaptureState.Searching, Message = "Zoeken naar de capture-kaart…" });
        var devices = EnumerateDevices();
        string match = _deviceMatch();
        var dev = devices.FirstOrDefault(d => match.Length > 0 && string.Equals(d.name, match, StringComparison.OrdinalIgnoreCase));
        if (dev.name == null)
            dev = devices.FirstOrDefault(d => match.Length > 0 && d.name.Contains(match, StringComparison.OrdinalIgnoreCase));
        if (dev.name == null)
            dev = devices.FirstOrDefault(d => CaptureHints.Any(h => d.name.Contains(h, StringComparison.OrdinalIgnoreCase)));
        if (dev.name == null)
        {
            SetStatus(new CaptureStatus { State = CaptureState.Searching, Message = "Geen capture-kaart gevonden" });
            return null;
        }

        SetStatus(new CaptureStatus { State = CaptureState.Connecting, DeviceName = dev.name, Message = "Verbinden…" });
        var session = new Session(this, dev.name, dev.link);
        try
        {
            session.Open();
            return session;
        }
        catch
        {
            session.Close();
            throw;
        }
    }

    bool DeviceStillPresent(string link)
    {
        try { return EnumerateDevices().Any(d => d.link == link); }
        catch { return true; }
    }

    // ---------- één verbinding met de kaart ----------

    sealed class Session : CallbackBase, IMFSourceReaderCallback
    {
        readonly VideoCapture _owner;
        readonly string _name, _link;
        IMFMediaSource? _source;
        IMFSourceReader? _reader;
        VideoMode? _mode;
        PixelLayout _layout;
        int _width, _height, _defaultPitch;

        readonly ManualResetEventSlim _ended = new(false);
        readonly ManualResetEventSlim _flushed = new(false);
        volatile string? _error;
        volatile bool _closing;
        int _framesThisSecond;
        readonly Stopwatch _fpsWatch = Stopwatch.StartNew();
        readonly Stopwatch _diag = Stopwatch.StartNew();
        bool _announced;

        public Session(VideoCapture owner, string name, string link)
        {
            _owner = owner; _name = name; _link = link;
        }

        public void Open()
        {
            using (var srcAttrs = MediaFactory.MFCreateAttributes(2))
            {
                srcAttrs.Set(MfGuids.DEVSOURCE_SOURCE_TYPE, MfGuids.DEVSOURCE_VIDCAP);
                srcAttrs.Set(MfGuids.DEVSOURCE_SYMBOLIC_LINK, _link);
                MediaFactory.MFCreateDeviceSource(srcAttrs, out _source).CheckError();
            }

            using (var rdAttrs = MediaFactory.MFCreateAttributes(3))
            {
                rdAttrs.Set(MfGuids.LOW_LATENCY, 1u);
                rdAttrs.Set(MfGuids.SOURCE_READER_ENABLE_VIDEO_PROCESSING, 0u);
                rdAttrs.Set(SourceReaderAttributeKeys.AsyncCallback, this);
                _reader = MediaFactory.MFCreateSourceReaderFromMediaSource(_source!, rdAttrs);
            }

            _reader.SetStreamSelection(AllStreams, false);
            _reader.SetStreamSelection(FirstVideoStream, true);

            // Alle standen van de kaart ophalen
            var modes = new List<VideoMode>();
            for (int i = 0; ; i++)
            {
                IMFMediaType mt;
                try { mt = _reader.GetNativeMediaType(FirstVideoStream, i); }
                catch (SharpGenException) { break; }
                using (mt)
                {
                    var (w, h) = MfGuids.Unpack(mt.GetUInt64(MfGuids.MT_FRAME_SIZE));
                    var (n, d) = MfGuids.Unpack(mt.GetUInt64(MfGuids.MT_FRAME_RATE));
                    modes.Add(new VideoMode(i, mt.GetGUID(MfGuids.MT_SUBTYPE), w, h, (uint)n, (uint)d)
                    {
                        // Goedkope kaarten bieden standen boven 1080p aan die ze niet halen; Elgato wel.
                        MaxRecommendedHeight = _name.Contains("Elgato", StringComparison.OrdinalIgnoreCase) ? 1440 : 1080,
                    });
                }
            }
            if (modes.Count == 0) throw new InvalidOperationException("De kaart biedt geen beeldstanden aan.");

            // Dubbele standen samenvoegen, sorteren van best naar minst
            var unique = modes.GroupBy(m => m.Key).Select(g => g.First()).OrderByDescending(m => m.Score).ToList();
            string key = _owner._requestedModeKey;
            _owner.ModesChanged?.Invoke(_name, unique.Where(m => m.Fps >= 29.5 || m.Key == key).ToList());

            var mode = unique.FirstOrDefault(m => m.Key == key) ?? unique[0];
            _mode = mode;
            Log.Write($"Kaart: {_name}, {unique.Count} standen, gekozen: {mode.Key} (gevraagd: {key})");

            using (var native = _reader.GetNativeMediaType(FirstVideoStream, mode.NativeIndex))
            {
                if (mode.IsUncompressed)
                {
                    _reader.SetCurrentMediaType(FirstVideoStream, native);
                    _layout = mode.Subtype == MfGuids.NV12 ? PixelLayout.NV12 : PixelLayout.YUY2;
                }
                else
                {
                    // Eerst de kaart zelf in deze stand zetten, dan de reader laten decoderen naar NV12.
                    using (var pd = _source!.CreatePresentationDescriptor())
                    {
                        pd.GetStreamDescriptorByIndex(0, out _, out IMFStreamDescriptor sd);
                        using var _sd = sd;
                        using var handler = sd.MediaTypeHandler;
                        handler.CurrentMediaType = native;
                    }
                    using var outType = MediaFactory.MFCreateMediaType();
                    outType.Set(MfGuids.MT_MAJOR_TYPE, MfGuids.MediaType_Video);
                    outType.Set(MfGuids.MT_SUBTYPE, MfGuids.NV12);
                    outType.Set(MfGuids.MT_FRAME_SIZE, MfGuids.Pack(mode.Width, mode.Height));
                    outType.Set(MfGuids.MT_FRAME_RATE, MfGuids.Pack((int)mode.FpsNum, (int)mode.FpsDen));
                    outType.Set(MfGuids.MT_INTERLACE_MODE, 2u); // progressive
                    _reader.SetCurrentMediaType(FirstVideoStream, outType);
                    _layout = PixelLayout.NV12;
                }
            }

            _width = mode.Width; _height = mode.Height;
            _owner._renderer.SetVideoRate((int)mode.FpsNum, (int)mode.FpsDen);
            _defaultPitch = _layout == PixelLayout.NV12 ? _width : _width * 2;
            Interlocked.Exchange(ref _owner._lastFrameTicks, 0);
            _owner._measuredFps = 0;
            _owner.SetStatus(new CaptureStatus { State = CaptureState.Connecting, DeviceName = _name, Mode = mode, Message = "Wachten op beeld…" });
            RequestNext();
        }

        /// <summary>
        /// IMFSourceReader::ReadSample in asynchrone stand. Alle uitvoer-pointers moeten dan NULL zijn,
        /// wat de Vortice-wrapper niet toestaat; daarom rechtstreeks via de COM-vtable (slot 9).
        /// </summary>
        unsafe void RequestNext()
        {
            var reader = _reader;
            if (reader == null || _closing) return;
            void** vtbl = *(void***)reader.NativePointer;
            var readSample = (delegate* unmanaged[Stdcall]<IntPtr, int, int, void*, void*, void*, void*, int>)vtbl[9];
            int hr = readSample(reader.NativePointer, FirstVideoStream, 0, null, null, null, null);
            if (hr < 0) End($"0x{(uint)hr:X8} ReadSample");
        }

        void End(string? error)
        {
            if (error != null && _error == null) _error = error;
            _ended.Set();
        }

        /// <summary>Wacht tot de verbinding eindigt (fout, herstart of stoppen). Geeft de fout terug.</summary>
        public string? WaitUntilEnded(VideoCapture owner)
        {
            var lastCheck = Stopwatch.StartNew();
            while (!owner._stop && !owner._restartRequested)
            {
                if (_ended.Wait(250)) return _error;
                // Zonder frames: controleer af en toe of de kaart er nog is (uitgetrokken zonder foutmelding).
                if (owner.SinceLastFrame.TotalSeconds > 2 && lastCheck.Elapsed.TotalSeconds > 2)
                {
                    lastCheck.Restart();
                    if (!owner.DeviceStillPresent(_link)) return "kaart niet meer aanwezig";
                }
            }
            return null;
        }

        // ---------- callbacks (Media Foundation-thread) ----------

        public void OnReadSample(Result hrStatus, int streamIndex, int streamFlags, long timestamp, IMFSample sample)
        {
            try
            {
                if (_closing) return;
                if (hrStatus.Failure) { End($"0x{(uint)hrStatus.Code:X8} tijdens lezen"); return; }
                var flags = (SourceReaderFlag)streamFlags;
                if ((flags & SourceReaderFlag.Error) != 0) { End("leesfout van de kaart"); return; }
                if ((flags & SourceReaderFlag.EndOfStream) != 0) { End("de kaart is gestopt met leveren"); return; }

                if (sample != null) HandleSample(sample);
                RequestNext();
            }
            catch (Exception ex)
            {
                End(Describe(ex));
            }
        }

        void HandleSample(IMFSample sample)
        {
            using (var buffer = sample.BufferCount == 1 ? sample.GetBufferByIndex(0) : sample.ConvertToContiguousBuffer())
            {
                var buffer2d = buffer.QueryInterfaceOrNull<IMF2DBuffer>();
                if (buffer2d != null)
                {
                    buffer2d.Lock2D(out IntPtr scan0, out int pitch);
                    try
                    {
                        if (_diag.ElapsedMilliseconds > 30000) { _diag.Restart(); LogFrame(scan0, pitch); }
                        if (SyncProbe.Enabled && pitch > 0) SyncProbe.Frame(scan0, pitch, _width, _height, _layout == PixelLayout.YUY2 ? 2 : 1);
                        if (pitch > 0) _owner._renderer.PresentFrame(scan0, pitch, _width, _height, _layout);
                        if (pitch > 0) _owner.FrameTap?.Invoke(scan0, pitch, _width, _height, _layout);
                    }
                    finally { buffer2d.Unlock2D(); buffer2d.Dispose(); }
                }
                else
                {
                    buffer.Lock(out IntPtr ptr, out _, out int len);
                    try
                    {
                        int needed = _layout == PixelLayout.NV12 ? _defaultPitch * _height * 3 / 2 : _defaultPitch * _height;
                        if (len >= needed) { _owner._renderer.PresentFrame(ptr, _defaultPitch, _width, _height, _layout); _owner.FrameTap?.Invoke(ptr, _defaultPitch, _width, _height, _layout); }
                    }
                    finally { buffer.Unlock(); }
                }
            }

            _framesThisSecond++;
            Interlocked.Exchange(ref _owner._lastFrameTicks, Stopwatch.GetTimestamp());
            if (_fpsWatch.ElapsedMilliseconds >= 1000)
            {
                _owner._measuredFps = _framesThisSecond * 1000.0 / _fpsWatch.ElapsedMilliseconds;
                _framesThisSecond = 0;
                _fpsWatch.Restart();
            }
            if (!_announced)
            {
                _announced = true;
                _owner.SetStatus(new CaptureStatus { State = CaptureState.Live, DeviceName = _name, Mode = _mode, Message = "Live" });
            }
        }

        unsafe void LogFrame(IntPtr data, int pitch)
        {
            long sum = 0; int n = 0;
            byte* p = (byte*)data;
            int step = _layout == PixelLayout.YUY2 ? 2 : 1;
            for (int y = _height / 8; y < _height; y += _height / 8)
                for (int x = _width / 8; x < _width; x += _width / 8)
                { sum += p[(long)y * pitch + x * step]; n++; }
            Log.Write($"frame {_width}x{_height} {_layout} pitch={pitch} luma≈{(n > 0 ? sum / n : 0)} fps={_owner._measuredFps:0.0}");
        }

        public void OnFlush(int streamIndex) => _flushed.Set();

        public void OnEvent(int streamIndex, IMFMediaEvent mediaEvent) { }

        // ---------- opruimen ----------

        public void Close()
        {
            _closing = true;
            if (_reader != null)
            {
                // Openstaande leesopdracht annuleren en wachten tot MF klaar is met ons.
                try { _reader.Flush(AllStreams); _flushed.Wait(500); } catch { }
                try { _reader.Dispose(); } catch { }
                _reader = null;
            }
            if (_source != null)
            {
                try { _source.Shutdown(); } catch { }
                try { _source.Dispose(); } catch { }
                _source = null;
            }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(1500);
    }
}
