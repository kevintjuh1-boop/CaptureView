using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace CaptureView;

/// <summary>Eén stand die de kaart aanbiedt.</summary>
public sealed record VideoMode(int NativeIndex, Guid Subtype, int Width, int Height, uint FpsNum, uint FpsDen)
{
    public double Fps => FpsDen == 0 ? 0 : (double)FpsNum / FpsDen;
    public string FormatName => MfGuids.SubtypeName(Subtype);
    public string Key => $"{Width}x{Height}@{Fps:0.##}:{FormatName}";
    public string Label => $"{Width} × {Height}   {Fps:0.##} fps   {FormatName}";
    public bool IsUncompressed => Subtype == MfGuids.NV12 || Subtype == MfGuids.YUY2;
    public string ResolutionLabel => ResLabel(Width, Height);

    /// <summary>Gangbare naam van een resolutie ("Full HD", "4K"…), of leeg als die er niet is.</summary>
    public static string ResLabel(int w, int h) => (w, h) switch
    {
        (3840, 2160) or (4096, 2160) => "4K",
        (2560, 1440) => "2K",
        (1920, 1080) => "Full HD",
        (1280, 720) => "HD",
        (720, 576) or (720, 480) or (640, 480) => "SD",
        _ => "",
    };

    /// <summary>
    /// Hoe 'goed' deze stand is. Deze kaart schaalt zelf naar elke resolutie en biedt daardoor ook
    /// onzinnige standen aan (1920×2160, 4K op 18 fps) die de USB-bandbreedte niet halen.
    /// Daarom eerst: 16:9, hoogstens 1080p (het maximum van Discord) en vloeiend (≥50 fps);
    /// daarbinnen de hoogste resolutie, dan fps, dan ongecomprimeerd.
    /// Kaarten die 1440p echt halen (Elgato) mogen tot 1440p (Discord Nitro); nooit boven 60 fps,
    /// want meer stuurt Discord niet door.
    /// </summary>
    public int MaxRecommendedHeight { get; init; } = 1080;
    public bool IsRecommended => Width * 9 == Height * 16 && Height <= MaxRecommendedHeight && Fps >= 49.5 && Fps <= 60.5;
    public (int, int, long, double, int) Score => (
        IsRecommended ? 1 : 0,
        Fps >= 49.5 ? 1 : 0,
        (long)Width * Height,
        Math.Round(Fps, 1),
        Subtype == MfGuids.NV12 ? 3 : Subtype == MfGuids.YUY2 ? 2 : Subtype == MfGuids.MJPG ? 1 : 0);
}

public enum CaptureState { Searching, Connecting, Live, NoFrames, Busy, Error }

public sealed class CaptureStatus
{
    public CaptureState State { get; init; }
    public string DeviceName { get; init; } = "";
    public VideoMode? Mode { get; init; }
    public double MeasuredFps { get; init; }
    public string Message { get; init; } = "";
}

static class MfGuids
{
    public static readonly Guid MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MT_ALL_SAMPLES_INDEPENDENT = new("c9173739-5e56-461c-b713-46fb995cb95f");
    public static readonly Guid MediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");

    public static readonly Guid NV12 = FourCC("NV12");
    public static readonly Guid YUY2 = FourCC("YUY2");
    public static readonly Guid MJPG = FourCC("MJPG");

    public static readonly Guid DEVSOURCE_SOURCE_TYPE = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    public static readonly Guid DEVSOURCE_VIDCAP = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    public static readonly Guid DEVSOURCE_FRIENDLY_NAME = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    public static readonly Guid DEVSOURCE_SYMBOLIC_LINK = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");

    public static readonly Guid LOW_LATENCY = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid READWRITE_DISABLE_CONVERTERS = new("98d5b065-1374-4847-8d5d-31520fee7156");
    public static readonly Guid SOURCE_READER_ENABLE_VIDEO_PROCESSING = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");

    public static Guid FourCC(string s) =>
        new((uint)(s[0] | s[1] << 8 | s[2] << 16 | s[3] << 24), 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xaa, 0x00, 0x38, 0x9b, 0x71);

    public static string SubtypeName(Guid g)
    {
        var b = g.ToByteArray();
        uint d1 = BitConverter.ToUInt32(b, 0);
        if (FourCC("XXXX").ToString()[8..] == g.ToString()[8..])
        {
            switch (d1)
            {
                case 20: return "RGB24";
                case 21: return "ARGB32";
                case 22: return "RGB32";
            }
            var chars = new[] { (char)(d1 & 0xff), (char)(d1 >> 8 & 0xff), (char)(d1 >> 16 & 0xff), (char)(d1 >> 24 & 0xff) };
            if (chars.All(c => c >= 0x20 && c < 0x7f)) return new string(chars).Trim();
        }
        return g.ToString()[..8];
    }

    public static (int, int) Unpack(ulong v) => ((int)(v >> 32), (int)(v & 0xffffffff));
    public static ulong Pack(int hi, int lo) => (ulong)(uint)hi << 32 | (uint)lo;
}

