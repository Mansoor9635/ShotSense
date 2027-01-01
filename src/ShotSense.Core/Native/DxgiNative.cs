using System.Runtime.InteropServices;

namespace ShotSense.Core.Native;

/// <summary>
/// Minimal zero-dependency COM vtable bindings for Direct3D 11 and DXGI 1.2 Desktop Duplication.
/// Verified against Windows SDK 10.0 headers (d3d11.h, dxgi.h, dxgi1_2.h).
/// </summary>
public static unsafe class DxgiNative
{
    public const int D3D_DRIVER_TYPE_UNKNOWN = 0;
    public const int D3D_DRIVER_TYPE_HARDWARE = 1;
    public const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    public const uint D3D11_SDK_VERSION = 7;

    public const int D3D_FEATURE_LEVEL_11_1 = 0xB100;
    public const int D3D_FEATURE_LEVEL_11_0 = 0xB000;
    public const int D3D_FEATURE_LEVEL_10_1 = 0xA100;
    public const int D3D_FEATURE_LEVEL_10_0 = 0xA000;

    public const int D3D11_USAGE_STAGING = 3;
    public const uint D3D11_CPU_ACCESS_READ = 0x20000;
    public const int D3D11_MAP_READ = 1;
    public const int DXGI_FORMAT_R16G16B16A16_FLOAT = 10;
    public const int DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    public const int DXGI_FORMAT_B8G8R8X8_UNORM = 88;

    public const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    public const int DXGI_ERROR_WAIT_TIMEOUT = unchecked((int)0x887A0027);
    public const int DXGI_ERROR_ACCESS_LOST = unchecked((int)0x887A0026);
    public const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    public const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);
    public const int DXGI_ERROR_INVALID_CALL = unchecked((int)0x887A0001);
    public const int DXGI_ERROR_UNSUPPORTED = unchecked((int)0x887A0004);

    public static readonly Guid IID_IDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    public static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    public static readonly Guid IID_IDXGIOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    public static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_MODE_DESC
    {
        public uint Width;
        public uint Height;
        public DXGI_RATIONAL RefreshRate;
        public int Format;
        public int ScanlineOrdering;
        public int Scaling;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_SAMPLE_DESC
    {
        public uint Count;
        public uint Quality;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DXGI_OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public Win32Native.RECT DesktopCoordinates;
        public int AttachedToDesktop;
        public int Rotation;
        public nint Monitor;

        public readonly string GetDeviceName()
        {
            fixed (char* p = DeviceName)
            {
                return new string(p);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_OUTDUPL_POINTER_POSITION
    {
        public Win32Native.POINT Position;
        public int Visible;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_OUTDUPL_FRAME_INFO
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public DXGI_OUTDUPL_POINTER_POSITION PointerPosition;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_TEXTURE2D_DESC
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public int Format;
        public DXGI_SAMPLE_DESC SampleDesc;
        public int Usage;
        public uint BindFlags;
        public uint CPUAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_MAPPED_SUBRESOURCE
    {
        public nint pData;
        public uint RowPitch;
        public uint DepthPitch;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3D11_BOX
    {
        public uint left;
        public uint top;
        public uint front;
        public uint right;
        public uint bottom;
        public uint back;
    }

    [DllImport("d3d11.dll", CallingConvention = CallingConvention.StdCall)]
    public static extern int D3D11CreateDevice(
        nint pAdapter,
        int driverType,
        nint software,
        uint flags,
        int* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out nint ppDevice,
        out int pFeatureLevel,
        out nint ppImmediateContext);

    public static void SafeRelease(ref nint ptr)
    {
        if (ptr != 0)
        {
            Marshal.Release(ptr);
            ptr = 0;
        }
    }

    public static int QueryInterface(nint obj, in Guid iid, out nint result)
    {
        Guid localIid = iid;
        var fn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtbl(obj)[0];
        nint outPtr = 0;
        int hr = fn(obj, &localIid, &outPtr);
        result = outPtr;
        return hr;
    }

    private static nint* GetVtbl(nint obj) => *(nint**)obj;

    // ID3D11Device vtable slots (IUnknown: 0..2)
    // 5: CreateTexture2D
    public static int D3D11Device_CreateTexture2D(nint device, in D3D11_TEXTURE2D_DESC desc, out nint texture)
    {
        D3D11_TEXTURE2D_DESC local = desc;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11_TEXTURE2D_DESC*, nint, nint*, int>)GetVtbl(device)[5];
        nint tex = 0;
        int hr = fn(device, &local, 0, &tex);
        texture = tex;
        return hr;
    }

    // ID3D11DeviceContext vtable slots (IUnknown: 0..2, ID3D11DeviceChild: 3..6)
    // 14: Map, 15: Unmap, 46: CopySubresourceRegion, 47: CopyResource
    public static int D3D11Context_Map(nint ctx, nint resource, uint subresource, int mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE mapped)
    {
        D3D11_MAPPED_SUBRESOURCE local = default;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, D3D11_MAPPED_SUBRESOURCE*, int>)GetVtbl(ctx)[14];
        int hr = fn(ctx, resource, subresource, mapType, mapFlags, &local);
        mapped = local;
        return hr;
    }

    public static void D3D11Context_Unmap(nint ctx, nint resource, uint subresource)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, uint, void>)GetVtbl(ctx)[15];
        fn(ctx, resource, subresource);
    }

    public static void D3D11Context_CopyResource(nint ctx, nint dstResource, nint srcResource)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint, void>)GetVtbl(ctx)[47];
        fn(ctx, dstResource, srcResource);
    }

    public static void D3D11Context_CopySubresourceRegion(
        nint ctx, nint dstResource, uint dstSubresource,
        uint dstX, uint dstY, uint dstZ,
        nint srcResource, uint srcSubresource, in D3D11_BOX srcBox)
    {
        D3D11_BOX box = srcBox;
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, D3D11_BOX*, void>)GetVtbl(ctx)[46];
        fn(ctx, dstResource, dstSubresource, dstX, dstY, dstZ, srcResource, srcSubresource, &box);
    }

    // ID3D11Texture2D vtable slots (IUnknown: 0..2, DeviceChild: 3..6, Resource: 7..9)
    // 10: GetDesc
    public static void D3D11Texture2D_GetDesc(nint texture, out D3D11_TEXTURE2D_DESC desc)
    {
        D3D11_TEXTURE2D_DESC local = default;
        var fn = (delegate* unmanaged[Stdcall]<nint, D3D11_TEXTURE2D_DESC*, void>)GetVtbl(texture)[10];
        fn(texture, &local);
        desc = local;
    }

    // IDXGIDevice vtable slots (IUnknown: 0..2, IDXGIObject: 3..6)
    // 7: GetAdapter
    public static int DXGIDevice_GetAdapter(nint dxgiDevice, out nint adapter)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint*, int>)GetVtbl(dxgiDevice)[7];
        nint outPtr = 0;
        int hr = fn(dxgiDevice, &outPtr);
        adapter = outPtr;
        return hr;
    }

    // IDXGIAdapter vtable slots (IUnknown: 0..2, IDXGIObject: 3..6)
    // 6: GetParent, 7: EnumOutputs
    public static int DXGIObject_GetParent(nint dxgiObj, in Guid iid, out nint parent)
    {
        Guid local = iid;
        var fn = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)GetVtbl(dxgiObj)[6];
        nint outPtr = 0;
        int hr = fn(dxgiObj, &local, &outPtr);
        parent = outPtr;
        return hr;
    }

    public static int DXGIFactory1_EnumAdapters1(nint factory1, uint adapterIndex, out nint adapter1)
    {
        // IDXGIFactory: 7 EnumAdapters; IDXGIFactory1: 12 EnumAdapters1
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)GetVtbl(factory1)[12];
        nint outPtr = 0;
        int hr = fn(factory1, adapterIndex, &outPtr);
        adapter1 = outPtr;
        return hr;
    }

    public static int DXGIAdapter_EnumOutputs(nint adapter, uint outputIndex, out nint output)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)GetVtbl(adapter)[7];
        nint outPtr = 0;
        int hr = fn(adapter, outputIndex, &outPtr);
        output = outPtr;
        return hr;
    }

    // IDXGIOutput vtable slots (IUnknown: 0..2, IDXGIObject: 3..6)
    // 7: GetDesc
    public static int DXGIOutput_GetDesc(nint output, out DXGI_OUTPUT_DESC desc)
    {
        DXGI_OUTPUT_DESC local = default;
        var fn = (delegate* unmanaged[Stdcall]<nint, DXGI_OUTPUT_DESC*, int>)GetVtbl(output)[7];
        int hr = fn(output, &local);
        desc = local;
        return hr;
    }

    // IDXGIOutput1 vtable slots (IDXGIOutput ends at 18: 7 GetDesc, 8 GetDisplayModeList, 9 FindClosestMatchingMode, 10 WaitForVBlank, 11 TakeOwnership, 12 ReleaseOwnership, 13 GetGammaControlCapabilities, 14 SetGammaControl, 15 GetGammaControl, 16 SetDisplaySurface, 17 GetDisplaySurfaceData, 18 GetFrameStatistics)
    // 19: GetDisplayModeList1, 20: FindClosestMatchingMode1, 21: GetDisplaySurfaceData1, 22: DuplicateOutput
    public static int DXGIOutput1_DuplicateOutput(nint output1, nint device, out nint outputDuplication)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)GetVtbl(output1)[22];
        nint outPtr = 0;
        int hr = fn(output1, device, &outPtr);
        outputDuplication = outPtr;
        return hr;
    }

    // IDXGIOutputDuplication vtable slots (IUnknown: 0..2, IDXGIObject: 3..6)
    // 7: GetDesc, 8: AcquireNextFrame, 9: GetFrameDirtyRects, 10: GetFrameMoveRects,
    // 11: GetFramePointerShape, 12: MapDesktopSurface, 13: UnMapDesktopSurface, 14: ReleaseFrame
    public static int DXGIOutputDupl_AcquireNextFrame(
        nint dupl, uint timeoutMs, out DXGI_OUTDUPL_FRAME_INFO frameInfo, out nint desktopResource)
    {
        DXGI_OUTDUPL_FRAME_INFO info = default;
        nint resource = 0;
        var fn = (delegate* unmanaged[Stdcall]<nint, uint, DXGI_OUTDUPL_FRAME_INFO*, nint*, int>)GetVtbl(dupl)[8];
        int hr = fn(dupl, timeoutMs, &info, &resource);
        frameInfo = info;
        desktopResource = resource;
        return hr;
    }

    public static int DXGIOutputDupl_ReleaseFrame(nint dupl)
    {
        var fn = (delegate* unmanaged[Stdcall]<nint, int>)GetVtbl(dupl)[14];
        return fn(dupl);
    }
}
