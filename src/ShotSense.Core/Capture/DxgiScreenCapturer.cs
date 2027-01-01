using System.Runtime.InteropServices;
using ShotSense.Core.Diagnostics;
using ShotSense.Core.Native;

namespace ShotSense.Core.Capture;

/// <summary>
/// High-performance Direct3D 11 + DXGI 1.2 Desktop Duplication capturer.
/// Reuses a single GPU staging texture per session and maps directly into BGRA32 memory.
/// Gracefully handles DXGI_ERROR_WAIT_TIMEOUT, DXGI_ERROR_ACCESS_LOST, and falls back to GDI when unavailable.
/// </summary>
public sealed unsafe class DxgiScreenCapturer : IDisposable
{
    private readonly object _captureLock = new();
    private nint _device;
    private nint _context;
    private nint _duplication;
    private nint _stagingTexture;
    private int _stagingFormat = DxgiNative.DXGI_FORMAT_B8G8R8A8_UNORM;
    private int _outputWidth;
    private int _outputHeight;
    private int _outputIndex;
    private Win32Native.RECT _outputBounds;
    private bool _disposed;
    private bool _available;
    private CaptureFrame? _lastFrame;
    private int _consecutiveBlackFrames;
    private DateTime _dxgiBackoffUntilUtc = DateTime.MinValue;

    public bool IsDxgiActive => _available && _duplication != 0;
    public bool IsHdrOutput => _stagingFormat == DxgiNative.DXGI_FORMAT_R16G16B16A16_FLOAT;
    public string ActiveBackend => IsDxgiActive
        ? (IsHdrOutput ? "DXGI Desktop Duplication (D3D11 HDR→sRGB)" : "DXGI Desktop Duplication (D3D11)")
        : "Win32 GDI BitBlt";
    public Win32Native.RECT OutputBounds => _outputBounds;
    public string? LastError { get; private set; }

    public DxgiScreenCapturer(int outputIndex = 0)
    {
        TryInitialize(outputIndex);
    }

    public static int FindOutputIndexForPoint(int screenX, int screenY)
    {
        try
        {
            int* featureLevels = stackalloc int[2] { DxgiNative.D3D_FEATURE_LEVEL_11_0, DxgiNative.D3D_FEATURE_LEVEL_10_0 };
            if (DxgiNative.D3D11CreateDevice(0, DxgiNative.D3D_DRIVER_TYPE_HARDWARE, 0, DxgiNative.D3D11_CREATE_DEVICE_BGRA_SUPPORT, featureLevels, 2, DxgiNative.D3D11_SDK_VERSION, out nint dev, out _, out nint ctx) < 0)
                return 0;
            nint dxgiDev = 0, adapter = 0, factory1 = 0;
            try
            {
                if (DxgiNative.QueryInterface(dev, DxgiNative.IID_IDXGIDevice, out dxgiDev) < 0) return 0;
                if (DxgiNative.DXGIDevice_GetAdapter(dxgiDev, out adapter) < 0) return 0;
                if (DxgiNative.DXGIObject_GetParent(adapter, DxgiNative.IID_IDXGIFactory1, out factory1) < 0 || factory1 == 0) return 0;

                int seen = 0;
                for (uint aIdx = 0; aIdx < 8; aIdx++)
                {
                    if (DxgiNative.DXGIFactory1_EnumAdapters1(factory1, aIdx, out nint candAdapter) < 0) break;
                    try
                    {
                        for (uint oIdx = 0; oIdx < 8; oIdx++)
                        {
                            if (DxgiNative.DXGIAdapter_EnumOutputs(candAdapter, oIdx, out nint candOut) < 0) break;
                            try
                            {
                                if (DxgiNative.DXGIOutput_GetDesc(candOut, out var desc) >= 0 && desc.DesktopCoordinates.Contains(screenX, screenY))
                                    return seen;
                                seen++;
                            }
                            finally { DxgiNative.SafeRelease(ref candOut); }
                        }
                    }
                    finally { DxgiNative.SafeRelease(ref candAdapter); }
                }
            }
            finally
            {
                DxgiNative.SafeRelease(ref factory1);
                DxgiNative.SafeRelease(ref adapter);
                DxgiNative.SafeRelease(ref dxgiDev);
                DxgiNative.SafeRelease(ref ctx);
                DxgiNative.SafeRelease(ref dev);
            }
        }
        catch { /* default to primary output 0 */ }
        return 0;
    }

    public bool TryInitialize(int outputIndex = 0)
    {
        ReleaseResources();
        _outputIndex = Math.Max(0, outputIndex);
        _available = false;
        LastError = null;

        try
        {
            int* featureLevels = stackalloc int[4]
            {
                DxgiNative.D3D_FEATURE_LEVEL_11_1,
                DxgiNative.D3D_FEATURE_LEVEL_11_0,
                DxgiNative.D3D_FEATURE_LEVEL_10_1,
                DxgiNative.D3D_FEATURE_LEVEL_10_0
            };

            int hr = DxgiNative.D3D11CreateDevice(
                0,
                DxgiNative.D3D_DRIVER_TYPE_HARDWARE,
                0,
                DxgiNative.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                featureLevels,
                4,
                DxgiNative.D3D11_SDK_VERSION,
                out _device,
                out _,
                out _context);

            if (hr < 0)
            {
                LastError = $"D3D11CreateDevice failed (0x{hr:X8}).";
                AppLogger.Warn("DXGI", LastError);
                return false;
            }

            hr = DxgiNative.QueryInterface(_device, DxgiNative.IID_IDXGIDevice, out nint dxgiDevice);
            if (hr < 0)
            {
                LastError = $"QueryInterface(IDXGIDevice) failed (0x{hr:X8}).";
                AppLogger.Warn("DXGI", LastError);
                ReleaseResources();
                return false;
            }

            nint adapter = 0;
            nint output = 0;
            nint output1 = 0;
            nint owningAdapter = 0;
            try
            {
                hr = DxgiNative.DXGIDevice_GetAdapter(dxgiDevice, out adapter);
                if (hr < 0) { LastError = $"GetAdapter failed (0x{hr:X8})."; AppLogger.Warn("DXGI", LastError); ReleaseResources(); return false; }

                uint foundAdapterIndex = 0;
                hr = DxgiNative.DXGIObject_GetParent(adapter, DxgiNative.IID_IDXGIFactory1, out nint factory1);
                if (hr >= 0 && factory1 != 0)
                {
                    try
                    {
                        // Walk all adapters/outputs so hybrid AMD+NVIDIA laptops locate secondary dGPU monitors too
                        int targetIdx = Math.Max(0, outputIndex);
                        int seen = 0;
                        bool found = false;
                        for (uint aIdx = 0; aIdx < 8 && !found; aIdx++)
                        {
                            if (DxgiNative.DXGIFactory1_EnumAdapters1(factory1, aIdx, out nint candidateAdapter) < 0)
                                break;
                            bool keepAdapter = false;
                            try
                            {
                                for (uint oIdx = 0; oIdx < 8; oIdx++)
                                {
                                    if (DxgiNative.DXGIAdapter_EnumOutputs(candidateAdapter, oIdx, out nint candidateOutput) < 0)
                                        break;
                                    if (seen == targetIdx)
                                    {
                                        output = candidateOutput;
                                        owningAdapter = candidateAdapter;
                                        foundAdapterIndex = aIdx;
                                        keepAdapter = true;
                                        found = true;
                                        break;
                                    }
                                    DxgiNative.SafeRelease(ref candidateOutput);
                                    seen++;
                                }
                            }
                            finally
                            {
                                if (!keepAdapter)
                                    DxgiNative.SafeRelease(ref candidateAdapter);
                            }
                        }
                    }
                    finally
                    {
                        DxgiNative.SafeRelease(ref factory1);
                    }
                }

                // On hybrid GPU laptops, DuplicateOutput MUST be called with a D3D11 device created on the adapter owning the target output.
                if (foundAdapterIndex > 0 && owningAdapter != 0)
                {
                    DxgiNative.SafeRelease(ref _context);
                    DxgiNative.SafeRelease(ref _device);
                    hr = DxgiNative.D3D11CreateDevice(
                        owningAdapter,
                        DxgiNative.D3D_DRIVER_TYPE_UNKNOWN,
                        0,
                        DxgiNative.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                        featureLevels,
                        4,
                        DxgiNative.D3D11_SDK_VERSION,
                        out _device,
                        out _,
                        out _context);
                    if (hr < 0)
                    {
                        LastError = $"D3D11CreateDevice(adapter {foundAdapterIndex}) failed (0x{hr:X8}).";
                        AppLogger.Warn("DXGI", LastError);
                        ReleaseResources();
                        return false;
                    }
                }

                if (output == 0)
                {
                    hr = DxgiNative.DXGIAdapter_EnumOutputs(adapter, (uint)outputIndex, out output);
                    if (hr < 0) { LastError = $"EnumOutputs({outputIndex}) failed (0x{hr:X8})."; AppLogger.Warn("DXGI", LastError); ReleaseResources(); return false; }
                }

                hr = DxgiNative.DXGIOutput_GetDesc(output, out var outDesc);
                if (hr < 0) { LastError = $"IDXGIOutput.GetDesc failed (0x{hr:X8})."; AppLogger.Warn("DXGI", LastError); ReleaseResources(); return false; }

                _outputBounds = outDesc.DesktopCoordinates;
                _outputWidth = _outputBounds.Width;
                _outputHeight = _outputBounds.Height;

                hr = DxgiNative.QueryInterface(output, DxgiNative.IID_IDXGIOutput1, out output1);
                if (hr < 0) { LastError = $"QueryInterface(IDXGIOutput1) failed (0x{hr:X8})."; AppLogger.Warn("DXGI", LastError); ReleaseResources(); return false; }

                hr = DxgiNative.DXGIOutput1_DuplicateOutput(output1, _device, out _duplication);
                if (hr < 0)
                {
                    LastError = $"DuplicateOutput failed (0x{hr:X8}). Falling back to GDI.";
                    AppLogger.Warn("DXGI", LastError);
                    ReleaseResources();
                    return false;
                }

                _stagingFormat = DxgiNative.DXGI_FORMAT_B8G8R8A8_UNORM;
                var texDesc = new DxgiNative.D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)_outputWidth,
                    Height = (uint)_outputHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = _stagingFormat,
                    SampleDesc = new DxgiNative.DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                    Usage = DxgiNative.D3D11_USAGE_STAGING,
                    BindFlags = 0,
                    CPUAccessFlags = DxgiNative.D3D11_CPU_ACCESS_READ,
                    MiscFlags = 0
                };

                hr = DxgiNative.D3D11Device_CreateTexture2D(_device, texDesc, out _stagingTexture);
                if (hr < 0)
                {
                    LastError = $"CreateTexture2D (staging) failed (0x{hr:X8}).";
                    AppLogger.Warn("DXGI", LastError);
                    ReleaseResources();
                    return false;
                }

                _available = true;
                return true;
            }
            finally
            {
                DxgiNative.SafeRelease(ref owningAdapter);
                DxgiNative.SafeRelease(ref output1);
                DxgiNative.SafeRelease(ref output);
                DxgiNative.SafeRelease(ref adapter);
                DxgiNative.SafeRelease(ref dxgiDevice);
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLogger.Warn("DXGI", $"DXGI initialization exception: {ex.Message}");
            ReleaseResources();
            return false;
        }
    }

    /// <summary>
    /// Captures the full primary/selected output or crops a screen-coordinate region using DXGI Desktop Duplication,
    /// transparently falling back to GDI BitBlt if DXGI cannot acquire a valid non-black live frame (or region spans multiple monitors).
    /// Pass <paramref name="allowCachedTimeoutFrame"/>=true only for continuous recording loops; one-shot screenshots always use false.
    /// </summary>
    public CaptureFrame CaptureRegion(
        int screenX,
        int screenY,
        int width,
        int height,
        bool includeCursor = false,
        uint timeoutMs = 40,
        bool allowCachedTimeoutFrame = false)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));

        CaptureFrame? full = null;
        bool needGdiFallback = false;
        lock (_captureLock)
        {
            if (_disposed || DateTime.UtcNow < _dxgiBackoffUntilUtc)
            {
                needGdiFallback = true;
            }
            else if (!IsDxgiActive)
            {
                // Retry initialization once backoff expires (e.g. after sleep/wake or display driver reset)
                TryInitialize(_outputIndex);
            }

            if (!needGdiFallback)
            {
                bool withinOutput =
                    IsDxgiActive &&
                    screenX >= _outputBounds.Left &&
                    screenY >= _outputBounds.Top &&
                    screenX + width <= _outputBounds.Right &&
                    screenY + height <= _outputBounds.Bottom;

                if (!withinOutput)
                    needGdiFallback = true;
                else
                    full = AcquireFullOutput(timeoutMs, allowCachedTimeoutFrame);
            }
        }

        if (needGdiFallback || full is null)
            return GdiScreenCapturer.CaptureRegion(screenX, screenY, width, height, includeCursor);

        int relX = screenX - _outputBounds.Left;
        int relY = screenY - _outputBounds.Top;
        CaptureFrame result = (relX == 0 && relY == 0 && width == full.Width && height == full.Height)
            ? full.Clone()
            : full.Crop(relX, relY, width, height);

        // Guard against unrendered/reset/DRM all-black DXGI frames: cross-check with GDI BitBlt before returning.
        if (full.IsAllBlack())
        {
            var gdiCheck = GdiScreenCapturer.CaptureRegion(screenX, screenY, width, height, includeCursor);
            if (!gdiCheck.IsAllBlack())
            {
                lock (_captureLock)
                {
                    _lastFrame = null;
                    _consecutiveBlackFrames++;
                    AppLogger.Warn("DXGI", $"DXGI returned an all-black frame while GDI saw live content (streak={_consecutiveBlackFrames}); using GDI and resetting duplication.");
                    if (_consecutiveBlackFrames >= 2)
                        _dxgiBackoffUntilUtc = DateTime.UtcNow.AddSeconds(5);
                    TryInitialize(_outputIndex);
                }
                return gdiCheck;
            }
        }
        else
        {
            _consecutiveBlackFrames = 0;
        }

        if (includeCursor)
            CompositeSystemCursor(result, screenX, screenY);

        return result;
    }

    private CaptureFrame? AcquireFullOutput(uint timeoutMs, bool allowCachedTimeoutFrame)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            nint desktopResource = 0;
            bool frameAcquired = false;
            try
            {
                int hr = DxgiNative.DXGIOutputDupl_AcquireNextFrame(_duplication, timeoutMs, out var frameInfo, out desktopResource);
                if (hr == DxgiNative.DXGI_ERROR_WAIT_TIMEOUT)
                {
                    // Static desktop: only continuous recording may reuse a verified cached frame.
                    // One-shot screenshots return null so CaptureRegion grabs a fresh live GDI BitBlt frame.
                    return (allowCachedTimeoutFrame && _lastFrame is not null && !_lastFrame.IsAllBlack())
                        ? _lastFrame
                        : null;
                }

                if (hr == DxgiNative.DXGI_ERROR_ACCESS_LOST ||
                    hr == DxgiNative.DXGI_ERROR_DEVICE_REMOVED ||
                    hr == DxgiNative.DXGI_ERROR_DEVICE_RESET ||
                    hr == DxgiNative.DXGI_ERROR_INVALID_CALL)
                {
                    LastError = $"DXGI access lost/device reset (0x{hr:X8}); reinitializing output {_outputIndex}.";
                    AppLogger.Warn("DXGI", LastError);
                    if (!TryInitialize(_outputIndex)) return null;
                    continue;
                }

                if (hr < 0 || desktopResource == 0)
                {
                    LastError = $"AcquireNextFrame failed (0x{hr:X8}).";
                    return null;
                }

                frameAcquired = true;

                // Reject empty newly-initialized sessions or cursor-only metadata frames (LastPresentTime == 0),
                // which contain unrendered all-zero GPU textures that EnsureOpaqueAlpha would turn solid black!
                if (frameInfo.LastPresentTime == 0 && frameInfo.AccumulatedFrames == 0)
                {
                    DxgiNative.SafeRelease(ref desktopResource);
                    DxgiNative.DXGIOutputDupl_ReleaseFrame(_duplication);
                    frameAcquired = false;
                    if (attempt == 0)
                        continue;
                    return allowCachedTimeoutFrame ? _lastFrame : null;
                }

                if (frameInfo.ProtectedContentMaskedOut != 0)
                    AppLogger.Warn("DXGI", "Protected DRM content was masked out by DXGI; falling back cleanly if frame is black.");

                hr = DxgiNative.QueryInterface(desktopResource, DxgiNative.IID_ID3D11Texture2D, out nint frameTexture);
                if (hr < 0 || frameTexture == 0)
                    return allowCachedTimeoutFrame ? _lastFrame : null;

                try
                {
                    DxgiNative.D3D11Texture2D_GetDesc(frameTexture, out var srcDesc);
                    if (srcDesc.Width != (uint)_outputWidth || srcDesc.Height != (uint)_outputHeight)
                    {
                        LastError = $"Desktop dimensions changed ({_outputWidth}x{_outputHeight} -> {srcDesc.Width}x{srcDesc.Height}); reinitializing DXGI.";
                        AppLogger.Info("DXGI", LastError);
                        DxgiNative.SafeRelease(ref desktopResource);
                        if (frameAcquired && _duplication != 0)
                        {
                            DxgiNative.DXGIOutputDupl_ReleaseFrame(_duplication);
                            frameAcquired = false;
                        }
                        TryInitialize(_outputIndex);
                        return null;
                    }

                    bool supportedFormat =
                        srcDesc.Format == DxgiNative.DXGI_FORMAT_B8G8R8A8_UNORM ||
                        srcDesc.Format == DxgiNative.DXGI_FORMAT_B8G8R8X8_UNORM ||
                        srcDesc.Format == DxgiNative.DXGI_FORMAT_R16G16B16A16_FLOAT;

                    if (!supportedFormat)
                    {
                        LastError = $"Unsupported DXGI desktop format {srcDesc.Format}; falling back to GDI BitBlt.";
                        AppLogger.Warn("DXGI", LastError);
                        return null;
                    }

                    // Recreate staging texture dynamically if desktop format switches between SDR BGRA8/BGRX8 and HDR FP16
                    if (srcDesc.Format != _stagingFormat)
                    {
                        DxgiNative.SafeRelease(ref _stagingTexture);
                        var stDesc = new DxgiNative.D3D11_TEXTURE2D_DESC
                        {
                            Width = (uint)_outputWidth,
                            Height = (uint)_outputHeight,
                            MipLevels = 1,
                            ArraySize = 1,
                            Format = srcDesc.Format,
                            SampleDesc = new DxgiNative.DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                            Usage = DxgiNative.D3D11_USAGE_STAGING,
                            BindFlags = 0,
                            CPUAccessFlags = DxgiNative.D3D11_CPU_ACCESS_READ,
                            MiscFlags = 0
                        };
                        if (DxgiNative.D3D11Device_CreateTexture2D(_device, stDesc, out _stagingTexture) < 0)
                            return null;
                        _stagingFormat = srcDesc.Format;
                    }

                    DxgiNative.D3D11Context_CopyResource(_context, _stagingTexture, frameTexture);
                }
                finally
                {
                    DxgiNative.SafeRelease(ref frameTexture);
                }

                hr = DxgiNative.D3D11Context_Map(_context, _stagingTexture, 0, DxgiNative.D3D11_MAP_READ, 0, out var mapped);
                if (hr < 0 || mapped.pData == 0)
                    return allowCachedTimeoutFrame ? _lastFrame : null;

                try
                {
                    var candidate = new CaptureFrame(_outputWidth, _outputHeight);
                    byte* srcBase = (byte*)mapped.pData;
                    fixed (byte* dstBase = candidate.Pixels)
                    {
                        if (_stagingFormat == DxgiNative.DXGI_FORMAT_R16G16B16A16_FLOAT)
                        {
                            for (int y = 0; y < _outputHeight; y++)
                            {
                                CaptureFrame.ConvertHdrFp16RowToBgra8(
                                    (ushort*)(srcBase + (long)y * mapped.RowPitch),
                                    dstBase + (long)y * candidate.Stride,
                                    _outputWidth);
                            }
                        }
                        else
                        {
                            long rowBytes = (long)_outputWidth * 4;
                            for (int y = 0; y < _outputHeight; y++)
                            {
                                Buffer.MemoryCopy(
                                    srcBase + (long)y * mapped.RowPitch,
                                    dstBase + (long)y * candidate.Stride,
                                    rowBytes,
                                    rowBytes);
                            }
                            candidate.EnsureOpaqueAlpha();
                        }
                    }

                    // Never poison _lastFrame with a black/masked/uninitialized frame!
                    if (frameInfo.ProtectedContentMaskedOut == 0 && !candidate.IsAllBlack())
                        _lastFrame = candidate;

                    return candidate;
                }
                finally
                {
                    DxgiNative.D3D11Context_Unmap(_context, _stagingTexture, 0);
                }
            }
            finally
            {
                DxgiNative.SafeRelease(ref desktopResource);
                if (frameAcquired && _duplication != 0)
                    DxgiNative.DXGIOutputDupl_ReleaseFrame(_duplication);
            }
        }
        return null;
    }

    private static void CompositeSystemCursor(CaptureFrame target, int originX, int originY)
    {
        var ci = new Win32Native.CURSORINFO { cbSize = Marshal.SizeOf<Win32Native.CURSORINFO>() };
        if (!Win32Native.GetCursorInfo(ref ci) || ci.flags != Win32Native.CURSOR_SHOWING || ci.hCursor == 0)
            return;

        if (!Win32Native.GetIconInfo(ci.hCursor, out var iconInfo))
            return;

        try
        {
            // Size patch dynamically from system cursor metrics so 150%-200% DPI cursors never clip
            int patchSize = Math.Clamp(Math.Max(Win32Native.GetSystemMetrics(Win32Native.SM_CXCURSOR), Win32Native.GetSystemMetrics(Win32Native.SM_CYCURSOR)), 64, 256);
            int cx = ci.ptScreenPos.X - iconInfo.xHotspot - originX;
            int cy = ci.ptScreenPos.Y - iconInfo.yHotspot - originY;
            if (cx < -patchSize || cy < -patchSize || cx > target.Width + patchSize || cy > target.Height + patchSize)
                return;

            // Render cursor onto a transparent DIB via DrawIconEx and alpha-blend only the hotspot neighborhood
            nint screenDc = Win32Native.GetDC(0);
            nint memDc = Win32Native.CreateCompatibleDC(screenDc);
            var bmi = new Win32Native.BITMAPINFO
            {
                bmiHeader = new Win32Native.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
                    biWidth = patchSize,
                    biHeight = -patchSize,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = Win32Native.BI_RGB
                }
            };
            nint dib = Win32Native.CreateDIBSection(memDc, ref bmi, Win32Native.DIB_RGB_COLORS, out nint bits, 0, 0);
            nint old = Win32Native.SelectObject(memDc, dib);
            try
            {
                // Copy underlying pixels first so XOR/monochrome cursors blend accurately
                for (int y = 0; y < patchSize; y++)
                {
                    int ty = cy + y;
                    if ((uint)ty >= (uint)target.Height) continue;
                    for (int x = 0; x < patchSize; x++)
                    {
                        int tx = cx + x;
                        if ((uint)tx >= (uint)target.Width) continue;
                        var p = target.GetPixel(tx, ty);
                        byte* d = (byte*)bits + (y * patchSize + x) * 4;
                        d[0] = p.B; d[1] = p.G; d[2] = p.R; d[3] = 255;
                    }
                }
                Win32Native.DrawIconEx(memDc, 0, 0, ci.hCursor, 0, 0, 0, 0, Win32Native.DI_NORMAL);
                Win32Native.GdiFlush();

                for (int y = 0; y < patchSize; y++)
                {
                    int ty = cy + y;
                    if ((uint)ty >= (uint)target.Height) continue;
                    for (int x = 0; x < patchSize; x++)
                    {
                        int tx = cx + x;
                        if ((uint)tx >= (uint)target.Width) continue;
                        byte* s = (byte*)bits + (y * patchSize + x) * 4;
                        target.SetPixel(tx, ty, s[0], s[1], s[2], 255);
                    }
                }
            }
            finally
            {
                Win32Native.SelectObject(memDc, old);
                Win32Native.DeleteObject(dib);
                Win32Native.DeleteDC(memDc);
                Win32Native.ReleaseDC(0, screenDc);
            }
        }
        finally
        {
            if (iconInfo.hbmMask != 0) Win32Native.DeleteObject(iconInfo.hbmMask);
            if (iconInfo.hbmColor != 0) Win32Native.DeleteObject(iconInfo.hbmColor);
        }
    }

    private void ReleaseResources()
    {
        _lastFrame = null;
        DxgiNative.SafeRelease(ref _stagingTexture);
        DxgiNative.SafeRelease(ref _duplication);
        DxgiNative.SafeRelease(ref _context);
        DxgiNative.SafeRelease(ref _device);
    }

    public void Dispose()
    {
        lock (_captureLock)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseResources();
        }
        GC.SuppressFinalize(this);
    }
}
