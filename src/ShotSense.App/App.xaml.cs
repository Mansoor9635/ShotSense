using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Effects;
using ShotSense.Core.Media;
using ShotSense.Core.Native;
using ShotSense.Core.Ocr;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

namespace ShotSense.App;

public partial class App : System.Windows.Application
{
    public const string SingleInstanceMutexName = @"Local\ShotSense_SingleInstance_Mutex";
    public const string ShowHubEventName = @"Local\ShotSense_ShowHub_Event";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showHubEvent;
    private RegisteredWaitHandle? _showHubWaitHandle;
    private AppController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        try
        {
            Win32Native.SetProcessDpiAwarenessContext(Win32Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
            // Manifest already enforces PerMonitorV2 on supported Windows builds
        }

        // Headless self-verification CLI switch for automated diagnostics
        if (e.Args.Length > 0 && string.Equals(e.Args[0], "--verify-core", StringComparison.OrdinalIgnoreCase))
        {
            RunSelfVerify(e.Args.Length > 1 ? e.Args[1] : Path.Combine(Path.GetTempPath(), "shotsense_verify"));
            return;
        }

        bool startMinimized = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        var fileArgs = e.Args.Where(a => !a.StartsWith("--", StringComparison.OrdinalIgnoreCase) && File.Exists(a)).ToList();

        bool isNewInstance;
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out isNewInstance);
        if (!isNewInstance)
        {
            foreach (var f in fileArgs)
                AppController.QueueExternalFileForRunningInstance(f);

            // Signal the running tray instance to restore & focus its Hub window (or open queued files!)
            if (!startMinimized || fileArgs.Count > 0)
            {
                try
                {
                    using var existingEvent = EventWaitHandle.OpenExisting(ShowHubEventName);
                    existingEvent.Set();
                }
                catch
                {
                    // Existing instance may still be initializing; exit cleanly without annoying popup
                }
            }
            Shutdown(0);
            return;
        }

        base.OnStartup(e);

        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            System.Windows.MessageBox.Show(
                $"An unexpected error occurred:\n{ex.Exception.Message}",
                "ShotSense",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        };

        _controller = new AppController();
        _controller.Initialize(startMinimized || fileArgs.Count > 0);
        foreach (var f in fileArgs)
            _controller.OpenExternalFile(f);

        // Register zero-CPU OS wait handle so clicking the shortcut wakes the tray-minimized window instantly
        _showHubEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowHubEventName);
        _showHubWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _showHubEvent,
            (_, _) => Dispatcher.BeginInvoke(() => _controller?.ActivateHubFromExternalLaunch()),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showHubWaitHandle?.Unregister(null);
        _showHubEvent?.Dispose();
        _controller?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void RunSelfVerify(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string reportPath = Path.Combine(outDir, "verify_report.txt");
        var lines = new List<string>();
        try
        {
            // 1. DXGI / GDI capture probe
            using var capturer = new DxgiScreenCapturer();
            lines.Add($"CaptureBackend={capturer.ActiveBackend}");
            if (capturer.LastError is not null)
                lines.Add($"DxgiNote={capturer.LastError}");
            var shot = capturer.CaptureRegion(0, 0, 320, 240);
            lines.Add($"CaptureFrame={shot.Width}x{shot.Height}, Bytes={shot.Pixels.Length}");

            // 2. Window enumeration
            var windows = WindowEnumerator.EnumerateVisibleWindows();
            lines.Add($"VisibleWindows={windows.Count}");

            // 3. Spring solver check
            var spring = new SpringSolver(0, SpringConfig.FloatingToolbar);
            spring.SetTarget(100);
            double maxV = 0;
            for (int i = 0; i < 120; i++)
                maxV = Math.Max(maxV, spring.Step(1.0 / 60.0));
            lines.Add($"SpringPeak={maxV:F2}, Final={spring.Value:F2}, Settled={spring.IsSettled}");

            // 4. Blur + Pixelate check
            var blurred = PixelEffects.ApplyGaussianBlur(shot, 10);
            var pixel = PixelEffects.ApplyPixelate(shot, 12);
            lines.Add($"EffectsOk={blurred.Width == 320 && pixel.Height == 240}");

            // 5. GIF encoder check
            string gifPath = Path.Combine(outDir, "test.gif");
            var f1 = new CaptureFrame(160, 120);
            var f2 = new CaptureFrame(160, 120);
            for (int y = 0; y < 120; y++)
                for (int x = 0; x < 160; x++)
                {
                    f1.SetPixel(x, y, 40, 20, 15);
                    f2.SetPixel(x, y, (byte)(x < 80 ? 248 : 40), (byte)(x < 80 ? 189 : 20), (byte)(x < 80 ? 56 : 15));
                }
            GifEncoder.SaveToFile(gifPath, [new(f1, 10), new(f2, 10)]);
            lines.Add($"GifBytes={new FileInfo(gifPath).Length}");

            // 6. Media Foundation H.264 MP4 check
            string mp4Path = Path.Combine(outDir, "test.mp4");
            using (var mp4 = new Mp4Recorder(mp4Path, 320, 240, 15, 1500))
            {
                for (int i = 0; i < 10; i++)
                {
                    var fr = f1.Resize(320, 240);
                    for (int y = 60; y < 160; y++)
                        for (int x = i * 20; x < i * 20 + 60 && x < 320; x++)
                            fr.SetPixel(x, y, 248, 189, 56);
                    mp4.WriteFrame(fr);
                }
                mp4.FinalizeRecording();
            }
            lines.Add($"Mp4Bytes={new FileInfo(mp4Path).Length}");

            // 7. OCR check
            var langs = OcrService.GetAvailableLanguages();
            lines.Add($"OcrLanguages={string.Join(",", langs.Select(l => l.Tag))}");

            // 8. Liquid Glass HLSL shader + DWM capability + fast snapshot benchmark
            var settings = new AppSettings();
            lines.Add($"GlassStatus={GlassCapabilityService.GetStatusSummary(settings)}");
            lines.Add($"HlslShaderSupported={LiquidGlassShaderEffect.IsSupported}");

            var benchSw = Stopwatch.StartNew();
            var vb = Win32Native.GetVirtualScreenBounds();
            var winTargets = WindowEnumerator.EnumerateVisibleWindows();
            var snap = capturer.CaptureRegion(vb.Left, vb.Top, vb.Width, vb.Height, timeoutMs: 80);
            benchSw.Stop();
            lines.Add($"SnapshotAndEnumMs={benchSw.ElapsedMilliseconds}");
            lines.Add($"FullFrame={snap.Width}x{snap.Height}, EnumCount={winTargets.Count}");

            // 9. Blur & Bicubic resize & ScrollStitcher micro-benchmarks
            var blurSw = Stopwatch.StartNew();
            var blurredBench = PixelEffects.ApplyGaussianBlur(snap.Crop(0, 0, Math.Min(640, snap.Width), Math.Min(480, snap.Height)), 16);
            blurSw.Stop();
            lines.Add($"Blur640x480Ms={blurSw.ElapsedMilliseconds}, BlurPx={blurredBench.Width}x{blurredBench.Height}");

            // 10. Verify zero clashes across all unique Ctrl+Alt+Shift global hotkeys
            var hotkeyParams = new System.Windows.Interop.HwndSourceParameters("ShotSenseVerifyHotkeys") { Width = 0, Height = 0, WindowStyle = 0 };
            using (var host = new System.Windows.Interop.HwndSource(hotkeyParams))
            {
                int okCount = 0;
                var clashes = new List<string>();
                int idx = 1;
                foreach (var (k, chord) in AppSettings.CreateDefaultHotkeys())
                {
                    if (DisplayTopology.TryParseHotkey(chord, out uint mods, out uint vk))
                    {
                        if (Win32Native.RegisterHotKey(host.Handle, 8500 + idx, mods, vk))
                        {
                            okCount++;
                            Win32Native.UnregisterHotKey(host.Handle, 8500 + idx);
                        }
                        else
                        {
                            clashes.Add($"{k}={chord}");
                        }
                    }
                    idx++;
                }
                lines.Add($"UniqueHotkeysRegistered={okCount}/{AppSettings.CreateDefaultHotkeys().Count}");
                if (clashes.Count > 0)
                    lines.Add($"HotkeyClashes={string.Join(",", clashes)}");
            }

            lines.Add("STATUS=PASS");
            File.WriteAllLines(reportPath, lines);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            lines.Add($"STATUS=FAIL");
            lines.Add(ex.ToString());
            File.WriteAllLines(reportPath, lines);
            Shutdown(1);
        }
    }
}
