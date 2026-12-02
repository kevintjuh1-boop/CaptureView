using System.Diagnostics;
using System.Runtime.CompilerServices;
using Vortice.Direct2D1;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace CaptureView;

public enum PixelLayout { NV12, YUY2 }

/// <summary>Beeldinstellingen voor de video-processor (zie <see cref="AppSettings"/>).</summary>
public sealed record ImageFilters(int Sharpness = 0, int Brightness = 0, int Contrast = 0, int Saturation = 0, bool FullRange = false)
{
    public static ImageFilters From(AppSettings s) => new(s.Sharpness, s.Brightness, s.Contrast, s.Saturation, s.FullRange);
}

/// <summary>
/// Zet ruwe capture-frames direct op de GPU: upload naar een texture, kleurconversie en schalen
/// via de hardware video processor van de videokaart, en meteen presenteren (geen wachtrij).
/// Alle methodes zijn thread-safe (capture-thread levert frames, UI-thread past de grootte aan).
/// </summary>
public sealed unsafe class VideoRenderer : IDisposable
{
    readonly object _lock = new();
    readonly IntPtr _hwnd;
    ID3D11Device _device;
    ID3D11DeviceContext _ctx;
    ID3D11VideoDevice _videoDevice;
    ID3D11VideoContext1 _videoContext;
    IDXGISwapChain1 _swapChain;
    ID3D11Texture2D? _backBuffer;
    ID3D11RenderTargetView? _rtv;
    ID3D11VideoProcessorOutputView? _outputView;

    // Invoer
    int _inW, _inH;
    PixelLayout _inLayout;
    bool _bt709;
    readonly ID3D11Texture2D?[] _staging = new ID3D11Texture2D?[3];
    int _stagingIndex;
    ID3D11Texture2D? _input;
    ID3D11VideoProcessorInputView? _inputView;
    ID3D11VideoProcessorEnumerator? _vpEnum;
    ID3D11VideoProcessor? _vp;
    bool _hasFrame;

    int _outW, _outH;

    // Herhaling: encoder-aftakking van het live beeld en de overlay (Direct2D op de backbuffer)
    ReplayBuffer? _ring;
    H264Encoder? _encoder;
    bool _encoderPending, _encoderFailed;
    int _fpsNum = 60, _fpsDen = 1;
    bool _replayMode;
    ReplayOverlay? _overlay;
    ID2D1Factory1? _d2dFactory;
    ID2D1Device? _d2dDevice;
    ID2D1DeviceContext? _dc;
    ID2D1Bitmap1? _target;
    ID3D11Texture2D? _freezeTex;
    ID2D1Bitmap1? _freezeBmp;
    bool _captureFreeze;
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    public static double Now => Clock.Elapsed.TotalSeconds;

    public string AdapterName { get; }

    public VideoRenderer(IntPtr hwnd, int width, int height)
    {
        _hwnd = hwnd;
        _outW = Math.Max(1, width);
        _outH = Math.Max(1, height);

        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(null, DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            levels, out ID3D11Device? device, out ID3D11DeviceContext? ctx).CheckError();
        _device = device!;
        _ctx = ctx!;

        using (var mt = _ctx.QueryInterface<ID3D11Multithread>())
            mt.SetMultithreadProtected(true);

        _videoDevice = _device.QueryInterface<ID3D11VideoDevice>();
        _videoContext = _ctx.QueryInterface<ID3D11VideoContext1>();

        using var dxgiDevice = _device.QueryInterface<IDXGIDevice1>();
        dxgiDevice.MaximumFrameLatency = 1; // nooit frames opsparen
        using var adapter = dxgiDevice.GetAdapter();
        AdapterName = adapter.Description.Description;
        using var factory = adapter.GetParent<IDXGIFactory2>();

        var desc = new SwapChainDescription1
        {
            Width = (uint)_outW,
            Height = (uint)_outH,
            Format = Format.B8G8R8A8_UNorm,
            BufferCount = 2,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0),
            SwapEffect = SwapEffect.FlipDiscard,
            Scaling = Scaling.Stretch,
            AlphaMode = AlphaMode.Ignore,
        };
        _swapChain = factory.CreateSwapChainForHwnd(_device, hwnd, desc);
        factory.MakeWindowAssociation(hwnd, WindowAssociationFlags.IgnoreAll);
        CreateTargets();
        ClearAndPresent();
    }

    void CreateTargets()
    {
        _backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        _rtv = _device.CreateRenderTargetView(_backBuffer);
        _outputView = null;
    }

    void ReleaseTargets()
    {
        if (_dc != null) _dc.Target = null;
        _target?.Dispose(); _target = null;
        _outputView?.Dispose(); _outputView = null;
        _rtv?.Dispose(); _rtv = null;
        _backBuffer?.Dispose(); _backBuffer = null;
    }

    public void Resize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        lock (_lock)
        {
            if (width == _outW && height == _outH) return;
            _outW = width; _outH = height;
            ReleaseTargets();
            _ctx.ClearState();
            _ctx.Flush();
            _swapChain.ResizeBuffers(2, (uint)width, (uint)height, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
            CreateTargets();
            if (_hasFrame) BltAndPresent(); else ClearAndPresent();
        }
    }

    /// <summary>Laat (opnieuw) het laatste frame zien, of zwart als er nog niets is.</summary>
    public void Redraw()
    {
        lock (_lock)
        {
            if (_hasFrame) BltAndPresent(); else ClearAndPresent();
        }
    }

    /// <summary>Wis het beeld (bijv. wanneer de kaart wegvalt).</summary>
    public void ShowBlack()
    {
        lock (_lock)
        {
            if (_replayMode) return; // de herhaling loopt gewoon door uit de buffer
            _hasFrame = false;
            ClearAndPresent();
        }
    }

    void ClearAndPresent()
    {
        if (_rtv == null) return;
        _ctx.ClearRenderTargetView(_rtv, new Color4(0, 0, 0, 1));
        DoPresent();
    }

    void EnsureInput(int w, int h, PixelLayout layout)
    {
        if (_input != null && w == _inW && h == _inH && layout == _inLayout) return;
        ReleaseInput();
        _inW = w; _inH = h; _inLayout = layout;
        _bt709 = h >= 720;
        var format = layout == PixelLayout.NV12 ? Format.NV12 : Format.YUY2;

        for (int i = 0; i < _staging.Length; i++)
        {
            _staging[i] = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging, BindFlags = BindFlags.None, CPUAccessFlags = CpuAccessFlags.Write,
            });
        }
        var content = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputWidth = (uint)w, InputHeight = (uint)h,
            OutputWidth = (uint)_outW, OutputHeight = (uint)_outH,
            InputFrameRate = new Rational(60, 1), OutputFrameRate = new Rational(60, 1),
            Usage = VideoUsage.OptimalSpeed,
        };
        _videoDevice.CreateVideoProcessorEnumerator(ref content, out _vpEnum).CheckError();
        _videoDevice.CreateVideoProcessor(_vpEnum, 0, out _vp).CheckError();

        var ivd = new VideoProcessorInputViewDescription
        {
            FourCC = 0,
            ViewDimension = VideoProcessorInputViewDimension.Texture2D,
            Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = 0 },
        };
        // Niet elke driver accepteert elke bind-vlag voor een video-invoertexture: probeer er een paar.
        foreach (var bind in new[] { BindFlags.Decoder, BindFlags.None, BindFlags.ShaderResource, BindFlags.RenderTarget })
        {
            ID3D11Texture2D tex;
            try
            {
                tex = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = format,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = bind, CPUAccessFlags = CpuAccessFlags.None,
                });
            }
            catch (Exception ex) { Log.Write($"invoertexture {format} bind={bind}: {ex.Message.Split('\n')[0]}"); continue; }
            var hr = _videoDevice.CreateVideoProcessorInputView(tex, _vpEnum, ivd, out _inputView);
            if (hr.Success && _inputView != null)
            {
                _input = tex;
                Log.Write($"invoer {w}x{h} {format}, bind={bind}");
                break;
            }
            Log.Write($"input view {format} bind={bind}: 0x{(uint)hr.Code:X8}");
            tex.Dispose();
        }
        if (_input == null || _inputView == null)
        {
            ReleaseInput();
            throw new InvalidOperationException($"De videokaart accepteert {format} niet als invoer.");
        }

        _videoContext.VideoProcessorSetStreamFrameFormat(_vp, 0, VideoFrameFormat.Progressive);
        _videoContext.VideoProcessorSetStreamAutoProcessingMode(_vp, 0, false); // geen 'verbeteringen' van de driver
        _videoContext.VideoProcessorSetOutputColorSpace1(_vp, ColorSpaceType.RgbFullG22NoneP709);
        _videoContext.VideoProcessorSetOutputBackgroundColor(_vp, false, new VideoColor { Rgba = new VideoColorRgba { R = 0, G = 0, B = 0, A = 1 } });
        _outputView?.Dispose(); _outputView = null;
        ApplyFilters();
    }

    // ---------- beeld: scherpte, kleur ----------

    ImageFilters _filters = new();
    bool _filtersLogged;

    /// <summary>Nieuwe beeldinstellingen; het laatste frame wordt meteen opnieuw getekend.</summary>
    public void SetFilters(ImageFilters f)
    {
        lock (_lock)
        {
            _filters = f;
            ApplyFilters();
            if (_hasFrame && !_replayMode) BltAndPresent();
        }
    }

    void ApplyFilters()
    {
        if (_vp == null || _vpEnum == null) return;
        var f = _filters;
        ColorSpaceType cs = (_bt709, f.FullRange) switch
        {
            (true, false) => ColorSpaceType.YcbcrStudioG22LeftP709,
            (true, true) => ColorSpaceType.YcbcrFullG22LeftP709,
            (false, false) => ColorSpaceType.YcbcrStudioG22LeftP601,
            _ => ColorSpaceType.YcbcrFullG22LeftP601,
        };
        _videoContext.VideoProcessorSetStreamColorSpace1(_vp, 0, cs);

        var caps = _vpEnum.VideoProcessorCaps;
        var log = new List<string>();
        Set(VideoProcessorFilter.EdgeEnhancement, VideoProcessorFilterCaps.EdgeEnhancement, f.Sharpness, fromZero: true);
        Set(VideoProcessorFilter.Brightness, VideoProcessorFilterCaps.Brightness, f.Brightness, fromZero: false);
        Set(VideoProcessorFilter.Contrast, VideoProcessorFilterCaps.Contrast, f.Contrast, fromZero: false);
        Set(VideoProcessorFilter.Saturation, VideoProcessorFilterCaps.Saturation, f.Saturation, fromZero: false);
        if (!_filtersLogged) { _filtersLogged = true; Log.Write("Beeldfilters: " + string.Join(", ", log)); }

        // value: scherpte 0…100 (vanaf het minimum), de rest -50…+50 rond de standaardwaarde van de driver.
        void Set(VideoProcessorFilter filter, VideoProcessorFilterCaps cap, int value, bool fromZero)
        {
            if ((caps.FilterCaps & cap) == 0) { log.Add($"{filter} niet ondersteund"); return; }
            _vpEnum.GetVideoProcessorFilterRange(filter, out var r).CheckError();
            int level = fromZero
                ? r.Minimum + (int)Math.Round((r.Maximum - r.Minimum) * value / 100.0)
                : value >= 0
                    ? r.Default + (int)Math.Round((r.Maximum - r.Default) * value / 50.0)
                    : r.Default + (int)Math.Round((r.Default - r.Minimum) * value / 50.0);
            bool enable = fromZero ? value > 0 : value != 0;
            _videoContext.VideoProcessorSetStreamFilter(_vp, 0, filter, enable, level);
            log.Add($"{filter} {r.Minimum}..{r.Maximum} (std {r.Default})");
        }
    }

    void ReleaseInput()
    {
        _inputView?.Dispose(); _inputView = null;
        _outputView?.Dispose(); _outputView = null;
        _vp?.Dispose(); _vp = null;
        _vpEnum?.Dispose(); _vpEnum = null;
        _input?.Dispose(); _input = null;
        for (int i = 0; i < _staging.Length; i++) { _staging[i]?.Dispose(); _staging[i] = null; }
    }

    /// <summary>
    /// Upload een frame (ruwe NV12/YUY2 bytes) en laat het meteen zien. Tijdens een herhaling wordt het
    /// live frame alleen nog doorgegeven aan de encoder (de buffer blijft vers), niet getoond.
    /// </summary>
    public void PresentFrame(IntPtr data, int pitch, int width, int height, PixelLayout layout)
    {
        long time = MfExtra.Now100ns();
        lock (_lock)
        {
            EnsureInput(width, height, layout);
            var staging = Upload(data, pitch, width, height, layout, height);
            if (_encoder != null && _encoder.Width == width && _encoder.Height == height) _encoder.Submit(_ctx, staging, time);
            else if (layout == PixelLayout.NV12) StartEncoder(width, height);
            if (_replayMode) return;
            _ctx.CopyResource(_input!, staging);
            _hasFrame = true;
            BltAndPresent();
        }
    }

    ID3D11Texture2D Upload(IntPtr data, int pitch, int width, int height, PixelLayout layout, int planeHeight)
    {
        var staging = _staging[_stagingIndex]!;
        _stagingIndex = (_stagingIndex + 1) % _staging.Length;
        var mapped = _ctx.Map(staging, 0, MapMode.Write, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* dst = (byte*)mapped.DataPointer;
            byte* src = (byte*)data;
            int dstPitch = (int)mapped.RowPitch;
            if (layout == PixelLayout.NV12)
            {
                CopyRows(dst, dstPitch, src, pitch, width, height);                                          // Y
                CopyRows(dst + dstPitch * height, dstPitch, src + (long)pitch * planeHeight, pitch, width, height / 2); // UV
            }
            else
            {
                CopyRows(dst, dstPitch, src, pitch, width * 2, height);
            }
        }
        finally { _ctx.Unmap(staging, 0); }
        return staging;
    }

    // ---------- herhaling ----------

    /// <summary>Zet de ringbuffer aan (null = uit). De encoder start vanzelf bij het eerstvolgende NV12-frame.</summary>
    public void EnableReplay(ReplayBuffer? ring)
    {
        H264Encoder? old;
        lock (_lock)
        {
            _ring = ring;
            old = _encoder; _encoder = null;
            _encoderFailed = false;
        }
        if (old != null) Task.Run(old.Dispose);
    }

    /// <summary>Nieuwe verbinding/stand: encoder opnieuw opzetten met de juiste fps, buffer wissen.</summary>
    public void SetVideoRate(int fpsNum, int fpsDen)
    {
        H264Encoder? old;
        lock (_lock)
        {
            _fpsNum = Math.Max(1, fpsNum); _fpsDen = Math.Max(1, fpsDen);
            old = _encoder; _encoder = null;
            _encoderFailed = false;
            _ring?.ClearVideo();
        }
        if (old != null) Task.Run(old.Dispose);
    }

    public bool ReplayAvailable { get { lock (_lock) return _encoder != null && _ring?.SequenceHeader != null; } }

    void StartEncoder(int w, int h)
    {
        if (_ring == null || _encoderPending || _encoderFailed) return;
        _encoderPending = true;
        var ring = _ring;
        int num = _fpsNum, den = _fpsDen;
        Task.Run(() =>
        {
            // Opstarten kost even (driver laden): buiten de lock, zodat het live beeld doorloopt.
            ring.Width = w; ring.Height = h; ring.FpsNum = num; ring.FpsDen = den;
            int bitrate = h >= 1400 ? 24_000_000 : h >= 1000 ? 16_000_000 : h >= 700 ? 10_000_000 : 6_000_000;
            var enc = H264Encoder.TryCreate(_device, w, h, num, den, ring, bitrate);
            H264Encoder? discard = null;
            lock (_lock)
            {
                _encoderPending = false;
                if (enc == null) _encoderFailed = true;
                else if (_ring != ring || _inW != w || _inH != h || _fpsNum != num) discard = enc;
                else { discard = _encoder; _encoder = enc; }
            }
            discard?.Dispose();
        });
    }

    /// <summary>Herhaling begint: live frames worden niet meer getoond, de overlay gaat aan.</summary>
    public void BeginReplay(ReplayOverlay overlay)
    {
        lock (_lock)
        {
            _replayMode = true;
            SetOverlay(overlay);
        }
    }

    void SetOverlay(ReplayOverlay? overlay)
    {
        if (!ReferenceEquals(_overlay, overlay)) _overlay?.Dispose();
        _overlay = overlay;
    }

    /// <summary>Upload een gedecodeerd herhaal-frame (NV12, UV-vlak op pitch × planeHeight).</summary>
    public void UploadReplayFrame(IntPtr data, int pitch, int width, int height, int planeHeight)
    {
        lock (_lock)
        {
            if (!_replayMode) return;
            EnsureInput(width, height, PixelLayout.NV12);
            var staging = Upload(data, pitch, width, height, PixelLayout.NV12, planeHeight);
            _ctx.CopyResource(_input!, staging);
            _hasFrame = true;
        }
    }

    /// <summary>Tekent het huidige herhaal-frame met overlay (de herhaal-thread roept dit ~60× per s aan).</summary>
    public void RenderReplay()
    {
        lock (_lock)
        {
            if (_replayMode && _hasFrame) BltAndPresent();
        }
    }

    /// <summary>
    /// Terug naar live: het laatste herhaal-frame wordt bevroren (kopie van de backbuffer) en vervaagt
    /// over de eerstvolgende live frames heen.
    /// </summary>
    public void EndReplay(double fadeSeconds)
    {
        lock (_lock)
        {
            if (!_replayMode) return;
            if (_hasFrame && _overlay != null)
            {
                _captureFreeze = true;
                BltAndPresent();
                _captureFreeze = false;
            }
            _replayMode = false;
            _overlay?.BeginFade(Now, fadeSeconds);
        }
    }

    bool EnsureD2D()
    {
        if (_dc == null)
        {
            try
            {
                _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(FactoryType.MultiThreaded, DebugLevel.None);
                using var dxgi = _device.QueryInterface<IDXGIDevice>();
                _d2dDevice = _d2dFactory.CreateDevice(dxgi);
                _dc = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
                _dc.UnitMode = UnitMode.Pixels;
            }
            catch (Exception ex)
            {
                Log.Write("Direct2D starten mislukt: " + ex.Message);
                return false;
            }
        }
        if (_target == null && _backBuffer != null)
        {
            using var surface = _backBuffer.QueryInterface<IDXGISurface>();
            _target = _dc.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
                new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore), 96, 96,
                BitmapOptions.Target | BitmapOptions.CannotDraw));
        }
        return _target != null;
    }

    void DrawOverlay()
    {
        var overlay = _overlay;
        if (overlay == null || !EnsureD2D()) return;
        bool active;
        _dc!.Target = _target;
        _dc.BeginDraw();
        try { active = overlay.Draw(_dc, _freezeBmp, _outW, _outH, Now); }
        catch (Exception ex) { Log.Write("overlay: " + ex.Message); active = false; }
        finally { _dc.EndDraw(); _dc.Target = null; }

        if (_captureFreeze) CaptureFreeze();
        else if (!active && !_replayMode)
        {
            SetOverlay(null);
            _freezeBmp?.Dispose(); _freezeBmp = null;
            _freezeTex?.Dispose(); _freezeTex = null;
        }
    }

    void CaptureFreeze()
    {
        if (_backBuffer == null || _dc == null) return;
        _freezeBmp?.Dispose(); _freezeBmp = null;
        _freezeTex?.Dispose();
        _freezeTex = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)_outW, Height = (uint)_outH, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
        });
        _ctx.CopyResource(_freezeTex, _backBuffer);
        using var surface = _freezeTex.QueryInterface<IDXGISurface>();
        _freezeBmp = _dc.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore), 96, 96, BitmapOptions.None));
    }

    static void CopyRows(byte* dst, int dstPitch, byte* src, int srcPitch, int rowBytes, int rows)
    {
        if (dstPitch == srcPitch)
        {
            Unsafe.CopyBlock(dst, src, (uint)(rowBytes + (long)srcPitch * (rows - 1)));
            return;
        }
        for (int y = 0; y < rows; y++)
            Unsafe.CopyBlock(dst + (long)y * dstPitch, src + (long)y * srcPitch, (uint)rowBytes);
    }

    void BltAndPresent()
    {
        if (_vp == null || _inputView == null || _backBuffer == null) { ClearAndPresent(); return; }
        if (_outputView == null)
        {
            var ovd = new VideoProcessorOutputViewDescription
            {
                ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
                Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 },
            };
            _videoDevice.CreateVideoProcessorOutputView(_backBuffer, _vpEnum!, ovd, out _outputView).CheckError();
        }

        // Beeldverhouding behouden (zwarte balken waar nodig)
        double scale = Math.Min((double)_outW / _inW, (double)_outH / _inH);
        int dw = (int)Math.Round(_inW * scale), dh = (int)Math.Round(_inH * scale);
        int dx = (_outW - dw) / 2, dy = (_outH - dh) / 2;

        _videoContext.VideoProcessorSetStreamSourceRect(_vp, 0, true, new Vortice.RawRect(0, 0, _inW, _inH));
        _videoContext.VideoProcessorSetStreamDestRect(_vp, 0, true, new Vortice.RawRect(dx, dy, dx + dw, dy + dh));
        _videoContext.VideoProcessorSetOutputTargetRect(_vp, true, new Vortice.RawRect(0, 0, _outW, _outH));

        var stream = new VideoProcessorStream { Enable = true, InputSurface = _inputView };
        _videoContext.VideoProcessorBlt(_vp, _outputView!, 0, 1, [stream]).CheckError();
        if (_overlay != null) DrawOverlay();
        DoPresent();
    }

    int _presentFailures;
    void DoPresent()
    {
        var hr = _swapChain.Present(0, PresentFlags.None);
        if (hr.Failure && _presentFailures++ < 5) Log.Write($"Present mislukt: 0x{(uint)hr.Code:X8}");
    }


    public void Dispose()
    {
        H264Encoder? enc;
        lock (_lock) { enc = _encoder; _encoder = null; _ring = null; }
        enc?.Dispose();
        lock (_lock)
        {
            SetOverlay(null);
            _freezeBmp?.Dispose(); _freezeTex?.Dispose();
            ReleaseInput();
            ReleaseTargets();
            _dc?.Dispose(); _d2dDevice?.Dispose(); _d2dFactory?.Dispose();
            _swapChain.Dispose();
            _videoContext.Dispose();
            _videoDevice.Dispose();
            _ctx.ClearState();
            _ctx.Dispose();
            _device.Dispose();
        }
    }
}
