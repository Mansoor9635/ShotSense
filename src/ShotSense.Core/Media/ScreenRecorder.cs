using System.Diagnostics;
using ShotSense.Core.Capture;
using ShotSense.Core.Diagnostics;

namespace ShotSense.Core.Media;

public enum RecordingFormat
{
    Mp4,
    Gif
}

public sealed record RecordingStatus(
    TimeSpan Elapsed,
    int FrameCount,
    bool IsPaused,
    string Backend,
    double CurrentFps,
    int DroppedFrames = 0);

/// <summary>
/// Threaded screen recording coordinator supporting both native H.264 MP4 (via Media Foundation)
/// and animated GIF89a (via pure-C# Octree + LZW encoder) using DXGI Desktop Duplication with GDI fallback.
/// </summary>
public sealed class ScreenRecorder : IDisposable
{
    private readonly int _x;
    private readonly int _y;
    private readonly int _width;
    private readonly int _height;
    private readonly int _targetFps;
    private readonly bool _includeCursor;
    private readonly bool _enableGifDithering;
    private readonly int _gifMaxWidth;
    private readonly bool _forceGdi;
    private readonly Mp4QualityProfile _mp4Profile;
    private readonly GifQualityProfile _gifProfile;
    private readonly int _mp4BitrateKbps;
    private readonly string _outputPath;
    private readonly RecordingFormat _format;

    private CancellationTokenSource? _cts;
    private Task? _worker;
    private volatile bool _paused;
    private volatile bool _disposed;
    private readonly object _stateLock = new();
    private readonly Stopwatch _elapsed = new();
    private int _frameCount;
    private int _droppedFrames;
    private Exception? _workerError;

    public event Action<RecordingStatus>? StatusUpdated;
    public RecordingFormat Format => _format;
    public string OutputPath => _outputPath;
    public string QualityLabel => _format == RecordingFormat.Gif ? _gifProfile.ShortLabel : _mp4Profile.ShortLabel;
    public int EffectiveMp4BitrateKbps => _mp4BitrateKbps;
    public int DroppedFrames => _droppedFrames;
    public bool IsRunning => _worker is { IsCompleted: false };
    public bool IsPaused => _paused;
    public Exception? LastError => _workerError;

    public ScreenRecorder(
        int x, int y, int width, int height,
        string outputPath,
        RecordingFormat format,
        int targetFps = 60,
        bool includeCursor = true,
        bool enableGifDithering = false,
        int gifMaxWidth = 0,
        Mp4QualityProfile? mp4Profile = null,
        GifQualityProfile? gifProfile = null,
        int? mp4BitrateKbpsOverride = null,
        bool forceGdi = false)
    {
        _x = x;
        _y = y;
        _width = Math.Max(16, width);
        _height = Math.Max(16, height);
        _outputPath = Path.GetFullPath(outputPath);
        _format = format;
        _mp4Profile = mp4Profile ?? QualityProfiles.GetMp4(QualityProfiles.DefaultMp4Id);
        _gifProfile = gifProfile ?? QualityProfiles.GetGif(QualityProfiles.DefaultGifId);
        _targetFps = format == RecordingFormat.Gif ? Math.Clamp(targetFps, 4, 30) : Math.Clamp(targetFps, 10, 60);
        _includeCursor = includeCursor;
        _enableGifDithering = enableGifDithering;
        // 0 means native full resolution (no downscale)
        _gifMaxWidth = gifMaxWidth <= 0 ? 0 : Math.Clamp(gifMaxWidth, 320, 7680);
        _mp4BitrateKbps = mp4BitrateKbpsOverride.HasValue
            ? Math.Max(500, mp4BitrateKbpsOverride.Value)
            : QualityProfiles.ComputeRecommendedMp4BitrateKbps(_width, _height, _targetFps, _mp4Profile);
        _forceGdi = forceGdi;
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (IsRunning) return;
            _cts = new CancellationTokenSource();
            _paused = false;
            _frameCount = 0;
            _droppedFrames = 0;
            _workerError = null;
            _elapsed.Restart();
            var token = _cts.Token;
            _worker = Task.Run(() => RunCaptureLoop(token), token);
        }
    }

    public void TogglePause()
    {
        lock (_stateLock)
        {
            _paused = !_paused;
            if (_paused) _elapsed.Stop();
            else _elapsed.Start();
        }
    }

    public async Task<string> StopAndSaveAsync(CancellationToken ct = default)
    {
        Task? worker;
        lock (_stateLock)
        {
            _cts?.Cancel();
            _elapsed.Stop();
            worker = _worker;
        }

        if (worker is not null)
        {
            await worker.WaitAsync(ct);
        }

        if (_workerError is not null)
            throw new InvalidOperationException($"Recording failed: {_workerError.Message}", _workerError);

        return _outputPath;
    }

    public void Cancel()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            try { _cts?.Cancel(); }
            catch (ObjectDisposedException) { /* already torn down */ }
            _elapsed.Stop();
        }
    }

    private void RunCaptureLoop(CancellationToken ct)
    {
        // Match DXGI output index to recording region center so secondary monitors use GPU Desktop Duplication too!
        int outputIdx = _forceGdi ? 0 : DxgiScreenCapturer.FindOutputIndexForPoint(_x + _width / 2, _y + _height / 2);
        using var capturer = _forceGdi ? null : new DxgiScreenCapturer(outputIdx);
        string backend = capturer is null ? "Win32 GDI BitBlt" : capturer.ActiveBackend;
        double frameIntervalMs = 1000.0 / _targetFps;
        var loopWatch = Stopwatch.StartNew();
        var lastStatusWatch = Stopwatch.StartNew();
        int framesSinceStatus = 0;

        Mp4Recorder? mp4 = null;
        List<GifEncoder.GifFrame>? gifFrames = null;
        long gifBytesUsed = 0;
        const long maxGifBufferBytes = 512L * 1024 * 1024; // Safety ceiling prevents OOM on long 1080p/4K GIF captures
        bool gifMemoryCapHit = false;
        long lastCaptureMs = 0;
        bool completedSuccessfully = false;

        try
        {
            if (ct.IsCancellationRequested)
                return;

            if (_format == RecordingFormat.Mp4)
            {
                mp4 = new Mp4Recorder(
                    _outputPath,
                    _width,
                    _height,
                    _targetFps,
                    bitrateKbps: _mp4BitrateKbps,
                    codecQuality: _mp4Profile.CodecQuality,
                    useHighProfile: _mp4Profile.UseHighProfile,
                    useQualityRateControl: _mp4Profile.UseQualityRateControl,
                    keyframeIntervalFrames: _mp4Profile.KeyframeIntervalFrames);
            }
            else
            {
                gifFrames = new List<GifEncoder.GifFrame>(Math.Min(512, _gifProfile.MaxFrames));
            }

            double nextTargetMs = 0;
            while (!ct.IsCancellationRequested)
            {
                if (_paused)
                {
                    Thread.Sleep(30);
                    nextTargetMs = loopWatch.Elapsed.TotalMilliseconds;
                    continue;
                }

                double nowMs = loopWatch.Elapsed.TotalMilliseconds;
                if (nowMs < nextTargetMs)
                {
                    int sleepMs = (int)Math.Max(1, nextTargetMs - nowMs);
                    if (sleepMs > 1) Thread.Sleep(sleepMs - 1);
                    continue;
                }

                var frame = capturer is not null
                    ? capturer.CaptureRegion(_x, _y, _width, _height, _includeCursor, timeoutMs: 25, allowCachedTimeoutFrame: true)
                    : GdiScreenCapturer.CaptureRegion(_x, _y, _width, _height, _includeCursor);

                if (_format == RecordingFormat.Mp4)
                {
                    long tsHns = (long)(_elapsed.Elapsed.TotalSeconds * 10_000_000.0);
                    long durHns = (long)(frameIntervalMs * 10_000);
                    mp4!.WriteFrame(frame, tsHns, durHns);
                }
                else
                {
                    CaptureFrame gifFrame = frame;
                    if (_gifMaxWidth > 0 && frame.Width > _gifMaxWidth)
                    {
                        int newH = Math.Max(1, (int)Math.Round(frame.Height * (_gifMaxWidth / (double)frame.Width)));
                        gifFrame = frame.Resize(_gifMaxWidth, newH);
                    }

                    long curMs = _elapsed.ElapsedMilliseconds;
                    int delayCs = _frameCount == 0
                        ? Math.Max(2, (int)Math.Round(100.0 / _targetFps))
                        : Math.Clamp((int)Math.Round((curMs - lastCaptureMs) / 10.0), 2, 50);
                    lastCaptureMs = curMs;

                    if (gifFrames!.Count < _gifProfile.MaxFrames && gifBytesUsed + gifFrame.Pixels.Length <= maxGifBufferBytes)
                    {
                        gifFrames.Add(new GifEncoder.GifFrame(gifFrame, delayCs));
                        gifBytesUsed += gifFrame.Pixels.Length;
                    }
                    else if (!gifMemoryCapHit)
                    {
                        gifMemoryCapHit = true;
                        AppLogger.Warn("GIF", $"Reached RAM buffer cap ({gifFrames.Count} frames, {gifBytesUsed / (1024 * 1024)} MB); stopping new frame buffering.");
                    }
                }

                _frameCount++;
                framesSinceStatus++;
                double behindMs = loopWatch.Elapsed.TotalMilliseconds - nextTargetMs;
                if (behindMs > frameIntervalMs)
                {
                    int skipped = (int)Math.Floor(behindMs / frameIntervalMs);
                    _droppedFrames += skipped;
                    nextTargetMs = loopWatch.Elapsed.TotalMilliseconds;
                }
                else
                {
                    nextTargetMs += frameIntervalMs;
                }

                if (lastStatusWatch.ElapsedMilliseconds >= 180)
                {
                    double fps = framesSinceStatus / Math.Max(0.05, lastStatusWatch.Elapsed.TotalSeconds);
                    StatusUpdated?.Invoke(new RecordingStatus(_elapsed.Elapsed, _frameCount, _paused, backend, fps, _droppedFrames));
                    framesSinceStatus = 0;
                    lastStatusWatch.Restart();
                }
            }

            // Finalize output cleanly
            if (_format == RecordingFormat.Mp4 && mp4 is not null)
            {
                if (mp4.FramesWritten > 0)
                {
                    mp4.FinalizeRecording();
                    completedSuccessfully = true;
                }
            }
            else if (_format == RecordingFormat.Gif && gifFrames is { Count: > 0 })
            {
                GifEncoder.SaveToFile(
                    _outputPath,
                    gifFrames,
                    loopForever: true,
                    enableDithering: _enableGifDithering,
                    maxColors: _gifProfile.MaxColors,
                    octreeDepth: _gifProfile.OctreeDepth,
                    pixelTolerance: _gifProfile.PixelTolerance,
                    fullSample: _gifProfile.FullSample);
                completedSuccessfully = true;
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop
        }
        catch (Exception ex)
        {
            _workerError = ex;
            AppLogger.Error("Recording", $"Capture loop failed for {_format}", ex);
        }
        finally
        {
            mp4?.Dispose();
            if (!completedSuccessfully && File.Exists(_outputPath))
            {
                try { File.Delete(_outputPath); }
                catch (Exception ex) { AppLogger.Warn("Recording", $"Could not delete partial output {_outputPath}: {ex.Message}"); }
            }
        }
    }

    public void Dispose()
    {
        Task? worker;
        CancellationTokenSource? cts;
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts?.Cancel(); }
            catch (ObjectDisposedException) { /* ignore */ }
            _elapsed.Stop();
            worker = _worker;
            cts = _cts;
            _cts = null;
        }
        if (worker is not null && !worker.IsCompleted)
        {
            try { worker.Wait(TimeSpan.FromSeconds(2)); }
            catch { /* worker error captured in _workerError */ }
        }
        cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
