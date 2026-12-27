using System.Runtime.InteropServices;

namespace ShotSense.Core.Native;

/// <summary>
/// Minimal zero-dependency COM vtable bindings for Windows Media Foundation IMFSinkWriter H.264 MP4 encoding.
/// Verified against Windows SDK 10.0 headers (mfapi.h, mfidl.h, mfobjects.h, mfreadwrite.h).
/// </summary>
public static unsafe class MediaFoundationNative
{
    public const uint MF_VERSION = 0x00020070;
    public const uint MFSTARTUP_FULL = 0;

    public const int COINIT_MULTITHREADED = 0x0;
    public const int COINIT_APARTMENTTHREADED = 0x2;

    // IMFMediaType attribute GUIDs
    public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MF_MT_VIDEO_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid MF_MT_MAX_KEYFRAME_SPACING = new("c16eb52b-73a1-476f-8d62-839d6a020652");

    // SinkWriter attributes
    public static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");

    // ICodecAPI interface & H.264 encoder tuning GUIDs (Windows SDK codecapi.h)
    public static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    public static readonly Guid CODECAPI_AVEncCommonRateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid CODECAPI_AVEncCommonQuality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391");
    public static readonly Guid CODECAPI_AVEncCommonQualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f");
    public static readonly Guid CODECAPI_AVEncH264CABACEnable = new("ee6cad62-d305-4248-a50e-e1b255f7caf8");

    // Media types & formats
    public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");

    public const uint MFVideoInterlace_Progressive = 2;
    public const uint eAVEncH264VProfile_High = 100;
    public const uint eAVEncCommonRateControlMode_Quality = 3;

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct ComVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint ulVal;
        [FieldOffset(8)] public short boolVal;

        public static ComVariant FromUInt32(uint v) => new() { vt = 19 /* VT_UI4 */, ulVal = v };
        public static ComVariant FromBool(bool v) => new() { vt = 11 /* VT_BOOL */, boolVal = v ? (short)-1 : (short)0 };
    }

    [DllImport("ole32.dll")]
    public static extern int CoInitializeEx(nint pvReserved, int dwCoInit);

    [DllImport("ole32.dll")]
    public static extern void CoUninitialize();

    [DllImport("mfplat.dll")]
    public static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll")]
    public static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    public static extern int MFCreateMediaType(out nint ppMFType);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateAttributes(out nint ppMFAttributes, uint cInitialSize);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateMemoryBuffer(uint cbMaxLength, out nint ppBuffer);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateSample(out nint ppIMFSample);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    public static extern int MFCreateSinkWriterFromURL(
        string pwszOutputURL,
        nint pByteStream,
        nint pAttributes,
        out nint ppSinkWriter);

    public static ulong Pack2UInt32AsUInt64(uint high, uint low) => ((ulong)high << 32) | low;

    private static nint* GetVtbl(nint obj) => *(nint**)obj;

    // IMFAttributes vtable slots (IUnknown: 0..2; IMFAttributes: 3..32)
    // 21: SetUINT32, 22: SetUINT64, 24: SetGUID
    public static int Attributes_SetUINT32(nint attrs, in Guid key, uint value)
    {
        Guid k = key;
        var fn = (delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)GetVtbl(attrs)[21];
        return fn(attrs, &k, value);
    }

    public static int Attributes_SetUINT64(nint attrs, in Guid key, ulong value)
    {
        Guid k = key;
        var fn = (delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)GetVtbl(attrs)[22];
        return fn(attrs, &k, value);
    }

    public static int Attributes_SetGUID(nint attrs, in Guid key, in Guid value)
    {
        Guid k = key;
        Guid v = value;
        var fn = (delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)GetVtbl(attrs)[24];
        return fn(attrs, &k, &v);
    }

    // IMFMediaBuffer vtable slots (IUnknown: 0..2)
    // 3: Lock, 4: Unlock, 5: GetCurrentLength, 6: SetCurrentLength, 7: GetMaxLength
    public static int MediaBuffer_Lock(nint buffer, out nint ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength)
    {
        nint p = 0;
        uint maxLen = 0, curLen = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint*, uint*, uint*, int>)GetVtbl(buffer)[3];
        int hr = fn(buffer, &p, &maxLen, &curLen);
        ppbBuffer = p;
        pcbMaxLength = maxLen;
        pcbCurrentLength = curLen;
        return hr;
    }

    public static int MediaBuffer_Unlock(nint buffer)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, int>)GetVtbl(buffer)[4];
        return fn(buffer);
    }

    public static int MediaBuffer_SetCurrentLength(nint buffer, uint cbCurrentLength)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, int>)GetVtbl(buffer)[6];
        return fn(buffer, cbCurrentLength);
    }

    // IMFSample vtable slots (IUnknown: 0..2, IMFAttributes: 3..32)
    // 33: GetSampleFlags, 34: SetSampleFlags, 35: GetSampleTime, 36: SetSampleTime,
    // 37: GetSampleDuration, 38: SetSampleDuration, 39: GetBufferCount, 40: GetBufferByIndex,
    // 41: ConvertToContiguousBuffer, 42: AddBuffer
    public static int Sample_SetSampleTime(nint sample, long hnsSampleTime)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, long, int>)GetVtbl(sample)[36];
        return fn(sample, hnsSampleTime);
    }

    public static int Sample_SetSampleDuration(nint sample, long hnsSampleDuration)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, long, int>)GetVtbl(sample)[38];
        return fn(sample, hnsSampleDuration);
    }

    public static int Sample_AddBuffer(nint sample, nint pBuffer)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, int>)GetVtbl(sample)[42];
        return fn(sample, pBuffer);
    }

    // IMFSinkWriter vtable slots (IUnknown: 0..2)
    // 3: AddStream, 4: SetInputMediaType, 5: BeginWriting, 6: WriteSample,
    // 7: SendStreamTick, 8: PlaceMarker, 9: NotifyEndOfSegment, 10: Flush, 11: Finalize
    public static int SinkWriter_AddStream(nint writer, nint pTargetMediaType, out uint pdwStreamIndex)
    {
        uint idx = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, uint*, int>)GetVtbl(writer)[3];
        int hr = fn(writer, pTargetMediaType, &idx);
        pdwStreamIndex = idx;
        return hr;
    }

    public static int SinkWriter_SetInputMediaType(nint writer, uint dwStreamIndex, nint pInputMediaType, nint pEncodingParameters)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)GetVtbl(writer)[4];
        return fn(writer, dwStreamIndex, pInputMediaType, pEncodingParameters);
    }

    public static int SinkWriter_BeginWriting(nint writer)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, int>)GetVtbl(writer)[5];
        return fn(writer);
    }

    public static int SinkWriter_WriteSample(nint writer, uint dwStreamIndex, nint pSample)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, nint, int>)GetVtbl(writer)[6];
        return fn(writer, dwStreamIndex, pSample);
    }

    public static int SinkWriter_Finalize(nint writer)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, int>)GetVtbl(writer)[11];
        return fn(writer);
    }

    // 12: GetServiceForStream
    public static int SinkWriter_GetServiceForStream(nint writer, uint dwStreamIndex, in Guid guidService, in Guid riid, out nint ppvObject)
    {
        Guid s = guidService;
        Guid r = riid;
        nint p = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, Guid*, nint*, int>)GetVtbl(writer)[12];
        int hr = fn(writer, dwStreamIndex, &s, &r, &p);
        ppvObject = p;
        return hr;
    }

    // ICodecAPI vtable slot 9: SetValue(const GUID* Api, VARIANT* Value)
    public static int CodecApi_SetValue(nint codecApi, in Guid api, ref ComVariant value)
    {
        Guid a = api;
        fixed (ComVariant* pv = &value)
        {
            var fn = (delegate* unmanaged[Stdcall]<nint, Guid*, ComVariant*, int>)GetVtbl(codecApi)[9];
            return fn(codecApi, &a, pv);
        }
    }
}
