using System.Runtime.CompilerServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace CaptureView;

public enum PixelLayout { NV12, YUY2 }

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
        _videoContext.VideoProcessorSetStreamColorSpace1(_vp, 0,
            _bt709 ? ColorSpaceType.YcbcrStudioG22LeftP709 : ColorSpaceType.YcbcrStudioG22LeftP601);
        _videoContext.VideoProcessorSetOutputColorSpace1(_vp, ColorSpaceType.RgbFullG22NoneP709);
        _videoContext.VideoProcessorSetOutputBackgroundColor(_vp, false, new VideoColor { Rgba = new VideoColorRgba { R = 0, G = 0, B = 0, A = 1 } });
        _outputView?.Dispose(); _outputView = null;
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

    /// <summary>Upload een frame (ruwe NV12/YUY2 bytes) en laat het meteen zien.</summary>
    public void PresentFrame(IntPtr data, int pitch, int width, int height, PixelLayout layout)
    {
        lock (_lock)
        {
            EnsureInput(width, height, layout);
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
                    CopyRows(dst, dstPitch, src, pitch, width, height);                       // Y
                    CopyRows(dst + dstPitch * height, dstPitch, src + pitch * height, pitch, width, height / 2); // UV
                }
                else
                {
                    CopyRows(dst, dstPitch, src, pitch, width * 2, height);
                }
            }
            finally { _ctx.Unmap(staging, 0); }

            _ctx.CopyResource(_input!, staging);
            _hasFrame = true;
            BltAndPresent();
        }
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
        lock (_lock)
        {
            ReleaseInput();
            ReleaseTargets();
            _swapChain.Dispose();
            _videoContext.Dispose();
            _videoDevice.Dispose();
            _ctx.ClearState();
            _ctx.Dispose();
            _device.Dispose();
        }
    }
}
