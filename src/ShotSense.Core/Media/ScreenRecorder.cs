using System.Diagnostics;
using ShotSense.Core.Capture;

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
    double CurrentFps);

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
    private readonly string _outputPath;
    private readonly RecordingFormat _format;

    private CancellationTokenSource? _cts;
    private Task? _worker;
    private volatile bool _paused;
    private readonly object _stateLock = new();
    private readonly Stopwatch _elapsed = new();
    private int _frameCount;
    private Exception? _workerError;

    public event Action<RecordingStatus>? StatusUpdated;
    public RecordingFormat Format => _format;
    public string OutputPath => _outputPath;
    public bool IsRunning => _worker is { IsCompleted: false };
    public bool IsPaused => _paused;
    public Exception? LastError => _workerError;

    public ScreenRecorder(
        int x, int y, int width, int height,
        string outputPath,
        RecordingFormat format,
        int targetFps = 30,
        bool includeCursor = true,
        bool enableGifDithering = false,
        int gifMaxWidth = 1080)
    {
        _x = x;
        _y = y;
        _width = Math.Max(16, width);
        _height = Math.Max(16, height);
        _outputPath = Path.GetFullPath(outputPath);
        _format = format;
        _targetFps = format == RecordingFormat.Gif ? Math.Clamp(targetFps, 4, 24) : Math.Clamp(targetFps, 10, 60);
        _includeCursor = includeCursor;
        _enableGifDithering = enableGifDithering;
        _gifMaxWidth = Math.Clamp(gifMaxWidth, 320, 1920);
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (IsRunning) return;
            _cts = new CancellationTokenSource();
            _paused = false;
            _frameCount = 0;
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
            _cts?.Cancel();
            _elapsed.Stop();
        }
    }

    private void RunCaptureLoop(CancellationToken ct)
    {
        using var capturer = new DxgiScreenCapturer();
        string backend = capturer.ActiveBackend;
        double frameIntervalMs = 1000.0 / _targetFps;
        var loopWatch = Stopwatch.StartNew();
        var lastStatusWatch = Stopwatch.StartNew();
        int framesSinceStatus = 0;

        Mp4Recorder? mp4 = null;
        List<GifEncoder.GifFrame>? gifFrames = null;
        long lastCaptureMs = 0;

        try
        {
            if (_format == RecordingFormat.Mp4)
            {
                mp4 = new Mp4Recorder(_outputPath, _width, _height, _targetFps, bitrateKbps: 6500);
            }
            else
            {
                gifFrames = new List<GifEncoder.GifFrame>(256);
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

                var frame = capturer.CaptureRegion(_x, _y, _width, _height, _includeCursor, timeoutMs: 25);

                if (_format == RecordingFormat.Mp4)
                {
                    long tsHns = _elapsed.ElapsedTicks * (10_000_000L) / Stopwatch.Frequency;
                    long durHns = (long)(frameIntervalMs * 10_000);
                    mp4!.WriteFrame(frame, tsHns, durHns);
                }
                else
                {
                    CaptureFrame gifFrame = frame;
                    if (frame.Width > _gifMaxWidth)
                    {
                        int newH = Math.Max(1, (int)Math.Round(frame.Height * (_gifMaxWidth / (double)frame.Width)));
                        gifFrame = frame.Resize(_gifMaxWidth, newH);
                    }

                    long curMs = _elapsed.ElapsedMilliseconds;
                    int delayCs = _frameCount == 0
                        ? Math.Max(4, (int)Math.Round(100.0 / _targetFps))
                        : Math.Clamp((int)Math.Round((curMs - lastCaptureMs) / 10.0), 3, 50);
                    lastCaptureMs = curMs;

                    // Keep memory bounded for very long GIF recordings (cap at 600 frames)
                    if (gifFrames!.Count < 600)
                        gifFrames.Add(new GifEncoder.GifFrame(gifFrame, delayCs));
                }

                _frameCount++;
                framesSinceStatus++;
                nextTargetMs = Math.Max(nextTargetMs + frameIntervalMs, loopWatch.Elapsed.TotalMilliseconds);

                if (lastStatusWatch.ElapsedMilliseconds >= 180)
                {
                    double fps = framesSinceStatus / Math.Max(0.05, lastStatusWatch.Elapsed.TotalSeconds);
                    StatusUpdated?.Invoke(new RecordingStatus(_elapsed.Elapsed, _frameCount, _paused, backend, fps));
                    framesSinceStatus = 0;
                    lastStatusWatch.Restart();
                }
            }

            // Finalize output cleanly
            if (_format == RecordingFormat.Mp4 && mp4 is not null)
            {
                if (mp4.FramesWritten > 0)
                    mp4.FinalizeRecording();
            }
            else if (_format == RecordingFormat.Gif && gifFrames is { Count: > 0 })
            {
                GifEncoder.SaveToFile(_outputPath, gifFrames, loopForever: true, enableDithering: _enableGifDithering);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal stop
        }
        catch (Exception ex)
        {
            _workerError = ex;
        }
        finally
        {
            mp4?.Dispose();
        }
    }

    public void Dispose()
    {
        Cancel();
        _cts?.Dispose();
        GC.SuppressFinalize(this);
    }
}
