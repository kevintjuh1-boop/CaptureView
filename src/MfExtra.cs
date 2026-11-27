using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.MediaFoundation;

namespace CaptureView;

/// <summary>Extra Media Foundation-constanten en kleine hulpjes die Vortice niet (handig) aanbiedt.</summary>
static class MfExtra
{
    public static readonly Guid H264 = MfGuids.FourCC("H264");
    public static readonly Guid MediaType_Audio = new("73647561-0000-0010-8000-00aa00389b71");
    public static readonly Guid AudioFloat = new("00000003-0000-0010-8000-00aa00389b71");
    public static readonly Guid AudioPcm = new("00000001-0000-0010-8000-00aa00389b71");
    public static readonly Guid AudioAac = new("00001610-0000-0010-8000-00aa00389b71");

    public static readonly Guid CategoryVideoEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    public static readonly Guid MsH264Decoder = new("62CE7E72-4C71-4d20-B15D-452831A87D9D");

    public static readonly Guid MT_AVG_BITRATE = new("20bc19f6-9c44-4d1a-a17f-b51cd0c0c0b6");
    public static readonly Guid MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    public static readonly Guid MT_MAX_KEYFRAME_SPACING = new("c16eb52b-73a1-476f-8d62-839d6a020652");
    public static readonly Guid MT_AUDIO_NUM_CHANNELS = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    public static readonly Guid MT_AUDIO_SAMPLES_PER_SECOND = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    public static readonly Guid MT_AUDIO_BITS_PER_SAMPLE = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    public static readonly Guid MT_AUDIO_BLOCK_ALIGNMENT = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    public static readonly Guid MT_AUDIO_AVG_BYTES_PER_SECOND = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    public static readonly Guid MT_AAC_PAYLOAD_TYPE = new("bfbabe79-7434-4d1c-94f0-72a3b9e17188");

    public static readonly Guid TRANSFORM_ASYNC_UNLOCK = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    public static readonly Guid MFT_FRIENDLY_NAME = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    public static readonly Guid SampleCleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
    public static readonly Guid READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");
    public static readonly Guid SINK_WRITER_DISABLE_THROTTLING = new("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");
    public static readonly Guid TRANSCODE_CONTAINERTYPE = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
    public static readonly Guid TRANSCODE_CONTAINERTYPE_MPEG4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");

    // ICodecAPI-eigenschappen
    public static readonly Guid AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid AVEncCommonMeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid AVEncMPVGOPSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid AVEncMPVDefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid AVLowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid AVEncVideoForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

    public const int METransformNeedInput = 601, METransformHaveOutput = 602, METransformDrainComplete = 603;
    public const int E_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
    public const int E_STREAM_CHANGE = unchecked((int)0xC00D6D61);
    public const int E_NOTACCEPTING = unchecked((int)0xC00D36B5);

    public static long Now100ns() => (long)(Stopwatch.GetTimestamp() * (10_000_000.0 / Stopwatch.Frequency));

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Variant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint ui4;
        [FieldOffset(8)] public short boolVal;
    }

    static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    /// <summary>ICodecAPI::SetValue (vtable-slot 9) met een VT_UI4 of VT_BOOL. Geeft de HRESULT terug.</summary>
    public static unsafe int CodecSet(IntPtr unknown, Guid prop, uint value, bool asBool = false)
    {
        var iid = IID_ICodecAPI;
        if (Marshal.QueryInterface(unknown, in iid, out IntPtr api) < 0 || api == IntPtr.Zero) return unchecked((int)0x80004002);
        try
        {
            var v = new Variant { vt = (ushort)(asBool ? 11 : 19) };
            if (asBool) v.boolVal = (short)(value != 0 ? -1 : 0); else v.ui4 = value;
            void** vtbl = *(void***)api;
            var setValue = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Variant*, int>)vtbl[9];
            return setValue(api, &prop, &v);
        }
        finally { Marshal.Release(api); }
    }

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(in Guid clsid, IntPtr outer, int ctx, in Guid iid, out IntPtr obj);

    public static IMFTransform CreateTransform(Guid clsid)
    {
        var iid = typeof(IMFTransform).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(clsid, IntPtr.Zero, 1 /*INPROC*/, iid, out IntPtr p));
        return new IMFTransform(p);
    }

    /// <summary>Annex-B NAL-units (start codes 00 00 01 / 00 00 00 01) doorlopen: (type, offset incl. startcode, lengte).</summary>
    public static IEnumerable<(int type, int start, int length)> Nals(byte[] data)
    {
        var starts = new List<(int sc, int payload)>();
        for (int i = 0; i + 3 <= data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                int sc = i > 0 && data[i - 1] == 0 ? i - 1 : i;
                starts.Add((sc, i + 3));
                i += 2;
            }
        }
        for (int k = 0; k < starts.Count; k++)
        {
            int end = k + 1 < starts.Count ? starts[k + 1].sc : data.Length;
            int p = starts[k].payload;
            if (p < data.Length) yield return (data[p] & 0x1f, starts[k].sc, end - starts[k].sc);
        }
    }
}
