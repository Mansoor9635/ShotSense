using ShotSense.Core.Capture;
using ShotSense.Core.Diagnostics;
using ShotSense.Core.Native;

namespace ShotSense.Core.Media;

/// <summary>
/// Hardware/software H.264 MP4 encoder built directly on Windows Media Foundation IMFSinkWriter.
/// Converts top-down BGRA32 CaptureFrames to bottom-up RGB32 input samples expected by the H.264 MFT.
/// Zero external ffmpeg dependencies.
/// </summary>
public sealed unsafe class Mp4Recorder : IDisposable
{
    private nint _sinkWriter;
    private uint _streamIndex;
    private readonly int _width;
    private readonly int _height;
    private readonly int _fps;
    private readonly long _frameDurationHns;
    private long _frameIndex;
    private bool _mfStarted;
    private bool _coInitialized;
    private bool _finalized;
    private bool _disposed;

    public string OutputPath { get; }
    public int Width => _width;
    public int Height => _height;
    public int Fps => _fps;
    public long FramesWritten => _frameIndex;

    public Mp4Recorder(
        string outputPath,
        int width,
        int height,
        int fps = 60,
        int bitrateKbps = 50000,
        int codecQuality = 100,
        bool useHighProfile = true,
        bool useQualityRateControl = true,
        int keyframeIntervalFrames = 60)
    {
        // H.264 requires even width and height dimensions
        _width = Math.Max(2, width & ~1);
        _height = Math.Max(2, height & ~1);
        _fps = Math.Clamp(fps, 1, 60);
        _frameDurationHns = 10_000_000L / _fps;
        OutputPath = Path.GetFullPath(outputPath);

        Directory.CreateDirectory(Path.GetDirectoryName(OutputPath)!);

        int coHr = MediaFoundationNative.CoInitializeEx(0, MediaFoundationNative.COINIT_MULTITHREADED);
        if (coHr >= 0) _coInitialized = true; // S_OK or S_FALSE; RPC_E_CHANGED_MODE leaves apartment intact

        int hr = MediaFoundationNative.MFStartup(MediaFoundationNative.MF_VERSION, MediaFoundationNative.MFSTARTUP_FULL);
        if (hr < 0)
        {
            if (_coInitialized)
            {
                MediaFoundationNative.CoUninitialize();
                _coInitialized = false;
            }
            throw new InvalidOperationException($"MFStartup failed (0x{hr:X8}).");
        }
        _mfStarted = true;

        nint attrs = 0;
        nint outType = 0;
        nint inType = 0;
        nint codecApi = 0;
        try
        {
            hr = MediaFoundationNative.MFCreateAttributes(out attrs, 1);
            if (hr >= 0)
                MediaFoundationNative.Attributes_SetUINT32(attrs, MediaFoundationNative.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);

            hr = MediaFoundationNative.MFCreateSinkWriterFromURL(OutputPath, 0, attrs, out _sinkWriter);
            if (hr < 0)
                throw new InvalidOperationException($"MFCreateSinkWriterFromURL failed (0x{hr:X8}).");

            // Output stream: H.264 (High Profile + high bitrate ceiling)
            hr = MediaFoundationNative.MFCreateMediaType(out outType);
            CheckHr(hr, "MFCreateMediaType (output)");
            CheckHr(MediaFoundationNative.Attributes_SetGUID(outType, MediaFoundationNative.MF_MT_MAJOR_TYPE, MediaFoundationNative.MFMediaType_Video), "Set out major type");
            CheckHr(MediaFoundationNative.Attributes_SetGUID(outType, MediaFoundationNative.MF_MT_SUBTYPE, MediaFoundationNative.MFVideoFormat_H264), "Set out subtype H264");
            CheckHr(MediaFoundationNative.Attributes_SetUINT32(outType, MediaFoundationNative.MF_MT_AVG_BITRATE, (uint)Math.Max(500, bitrateKbps) * 1000u), "Set bitrate");
            CheckHr(MediaFoundationNative.Attributes_SetUINT32(outType, MediaFoundationNative.MF_MT_INTERLACE_MODE, MediaFoundationNative.MFVideoInterlace_Progressive), "Set out interlace");
            CheckHr(MediaFoundationNative.Attributes_SetUINT64(outType, MediaFoundationNative.MF_MT_FRAME_SIZE, MediaFoundationNative.Pack2UInt32AsUInt64((uint)_width, (uint)_height)), "Set out frame size");
            CheckHr(MediaFoundationNative.Attributes_SetUINT64(outType, MediaFoundationNative.MF_MT_FRAME_RATE, MediaFoundationNative.Pack2UInt32AsUInt64((uint)_fps, 1)), "Set out fps");
            CheckHr(MediaFoundationNative.Attributes_SetUINT64(outType, MediaFoundationNative.MF_MT_PIXEL_ASPECT_RATIO, MediaFoundationNative.Pack2UInt32AsUInt64(1, 1)), "Set out PAR");
            if (useHighProfile)
                MediaFoundationNative.Attributes_SetUINT32(outType, MediaFoundationNative.MF_MT_VIDEO_PROFILE, MediaFoundationNative.eAVEncH264VProfile_High);
            if (keyframeIntervalFrames > 0)
                MediaFoundationNative.Attributes_SetUINT32(outType, MediaFoundationNative.MF_MT_MAX_KEYFRAME_SPACING, (uint)keyframeIntervalFrames);

            CheckHr(MediaFoundationNative.SinkWriter_AddStream(_sinkWriter, outType, out _streamIndex), "AddStream");

            // Input stream: RGB32 (BGRA32 bottom-up layout is standard for MF RGB32)
            hr = MediaFoundationNative.MFCreateMediaType(out inType);
            CheckHr(hr, "MFCreateMediaType (input)");
            CheckHr(MediaFoundationNative.Attributes_SetGUID(inType, MediaFoundationNative.MF_MT_MAJOR_TYPE, MediaFoundationNative.MFMediaType_Video), "Set in major type");
            CheckHr(MediaFoundationNative.Attributes_SetGUID(inType, MediaFoundationNative.MF_MT_SUBTYPE, MediaFoundationNative.MFVideoFormat_RGB32), "Set in subtype RGB32");
            CheckHr(MediaFoundationNative.Attributes_SetUINT32(inType, MediaFoundationNative.MF_MT_INTERLACE_MODE, MediaFoundationNative.MFVideoInterlace_Progressive), "Set in interlace");
            CheckHr(MediaFoundationNative.Attributes_SetUINT64(inType, MediaFoundationNative.MF_MT_FRAME_SIZE, MediaFoundationNative.Pack2UInt32AsUInt64((uint)_width, (uint)_height)), "Set in frame size");
            CheckHr(MediaFoundationNative.Attributes_SetUINT64(inType, MediaFoundationNative.MF_MT_FRAME_RATE, MediaFoundationNative.Pack2UInt32AsUInt64((uint)_fps, 1)), "Set in fps");
            CheckHr(MediaFoundationNative.Attributes_SetUINT64(inType, MediaFoundationNative.MF_MT_PIXEL_ASPECT_RATIO, MediaFoundationNative.Pack2UInt32AsUInt64(1, 1)), "Set in PAR");

            CheckHr(MediaFoundationNative.SinkWriter_SetInputMediaType(_sinkWriter, _streamIndex, inType, 0), "SetInputMediaType");

            // Best-effort ICodecAPI tuning on the H.264 MFT (ignored gracefully if hardware driver doesn't expose an option)
            if (MediaFoundationNative.SinkWriter_GetServiceForStream(_sinkWriter, _streamIndex, Guid.Empty, MediaFoundationNative.IID_ICodecAPI, out codecApi) >= 0 && codecApi != 0)
            {
                if (useQualityRateControl)
                {
                    var rc = MediaFoundationNative.ComVariant.FromUInt32(MediaFoundationNative.eAVEncCommonRateControlMode_Quality);
                    MediaFoundationNative.CodecApi_SetValue(codecApi, MediaFoundationNative.CODECAPI_AVEncCommonRateControlMode, ref rc);
                }

                var qVal = MediaFoundationNative.ComVariant.FromUInt32((uint)Math.Clamp(codecQuality, 1, 100));
                MediaFoundationNative.CodecApi_SetValue(codecApi, MediaFoundationNative.CODECAPI_AVEncCommonQuality, ref qVal);

                var qvs = MediaFoundationNative.ComVariant.FromUInt32(100);
                MediaFoundationNative.CodecApi_SetValue(codecApi, MediaFoundationNative.CODECAPI_AVEncCommonQualityVsSpeed, ref qvs);

                var cabac = MediaFoundationNative.ComVariant.FromBool(true);
                MediaFoundationNative.CodecApi_SetValue(codecApi, MediaFoundationNative.CODECAPI_AVEncH264CABACEnable, ref cabac);
            }

            CheckHr(MediaFoundationNative.SinkWriter_BeginWriting(_sinkWriter), "BeginWriting");
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            DxgiNative.SafeRelease(ref codecApi);
            DxgiNative.SafeRelease(ref inType);
            DxgiNative.SafeRelease(ref outType);
            DxgiNative.SafeRelease(ref attrs);
        }
    }

    public void WriteFrame(CaptureFrame frame, long? customTimestampHns = null, long? customDurationHns = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finalized) throw new InvalidOperationException("Mp4Recorder has already been finalized.");

        // Preserve exact 1:1 sharpness when region width/height only differed by 1px for H.264 even-dimension alignment
        CaptureFrame source;
        if (frame.Width == _width && frame.Height == _height)
            source = frame;
        else if (frame.Width >= _width && frame.Height >= _height && (frame.Width - _width) <= 1 && (frame.Height - _height) <= 1)
            source = frame.Crop(0, 0, _width, _height);
        else
            source = frame.Resize(_width, _height);

        uint bufferBytes = (uint)(_width * _height * 4);
        nint mediaBuffer = 0;
        nint sample = 0;
        try
        {
            CheckHr(MediaFoundationNative.MFCreateMemoryBuffer(bufferBytes, out mediaBuffer), "MFCreateMemoryBuffer");
            CheckHr(MediaFoundationNative.MediaBuffer_Lock(mediaBuffer, out nint destPtr, out _, out _), "MediaBuffer.Lock");

            try
            {
                // Flip top-down BGRA32 into bottom-up RGB32 scanlines expected by Media Foundation H.264 encoder
                int rowBytes = _width * 4;
                byte* dst = (byte*)destPtr;
                fixed (byte* src = source.Pixels)
                {
                    for (int y = 0; y < _height; y++)
                    {
                        byte* srcRow = src + (_height - 1 - y) * source.Stride;
                        byte* dstRow = dst + y * rowBytes;
                        Buffer.MemoryCopy(srcRow, dstRow, rowBytes, rowBytes);
                    }
                }
            }
            finally
            {
                MediaFoundationNative.MediaBuffer_Unlock(mediaBuffer);
            }

            CheckHr(MediaFoundationNative.MediaBuffer_SetCurrentLength(mediaBuffer, bufferBytes), "SetCurrentLength");
            CheckHr(MediaFoundationNative.MFCreateSample(out sample), "MFCreateSample");
            CheckHr(MediaFoundationNative.Sample_AddBuffer(sample, mediaBuffer), "AddBuffer");

            long timestamp = customTimestampHns ?? (_frameIndex * _frameDurationHns);
            long duration = customDurationHns ?? _frameDurationHns;
            CheckHr(MediaFoundationNative.Sample_SetSampleTime(sample, timestamp), "SetSampleTime");
            CheckHr(MediaFoundationNative.Sample_SetSampleDuration(sample, duration), "SetSampleDuration");

            CheckHr(MediaFoundationNative.SinkWriter_WriteSample(_sinkWriter, _streamIndex, sample), "WriteSample");
            _frameIndex++;
        }
        finally
        {
            DxgiNative.SafeRelease(ref sample);
            DxgiNative.SafeRelease(ref mediaBuffer);
        }
    }

    public void FinalizeRecording()
    {
        if (_finalized || _sinkWriter == 0) return;
        _finalized = true;
        int hr = MediaFoundationNative.SinkWriter_Finalize(_sinkWriter);
        if (hr < 0)
            throw new InvalidOperationException($"IMFSinkWriter.Finalize failed (0x{hr:X8}).");
    }

    private static void CheckHr(int hr, string context)
    {
        if (hr < 0)
            throw new InvalidOperationException($"Media Foundation {context} failed (0x{hr:X8}).");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (!_finalized && _sinkWriter != 0 && _frameIndex > 0)
                MediaFoundationNative.SinkWriter_Finalize(_sinkWriter);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MP4", $"Finalization during disposal failed: {ex.Message}");
        }

        DxgiNative.SafeRelease(ref _sinkWriter);

        if (_mfStarted)
        {
            MediaFoundationNative.MFShutdown();
            _mfStarted = false;
        }
        if (_coInitialized)
        {
            MediaFoundationNative.CoUninitialize();
            _coInitialized = false;
        }
        GC.SuppressFinalize(this);
    }
}
