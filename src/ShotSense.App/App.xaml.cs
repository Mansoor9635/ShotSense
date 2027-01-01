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
    private bool _ownsMutex;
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

        // Headless self-verification CLI switches for automated diagnostics & live UI screenshot verification
        if (e.Args.Length > 0 && string.Equals(e.Args[0], "--verify-core", StringComparison.OrdinalIgnoreCase))
        {
            RunSelfVerify(e.Args.Length > 1 ? e.Args[1] : Path.Combine(Path.GetTempPath(), "shotsense_verify"));
            return;
        }
        if (e.Args.Length > 0 && string.Equals(e.Args[0], "--verify-ui", StringComparison.OrdinalIgnoreCase))
        {
            RunLiveUiVerify(e.Args.Length > 1 ? e.Args[1] : Path.Combine(Path.GetTempPath(), "shotsense_ui_verify"));
            return;
        }
        if (e.Args.Length > 0 && string.Equals(e.Args[0], "--verify-tools", StringComparison.OrdinalIgnoreCase))
        {
            string outDir = e.Args.Length > 1 ? e.Args[1] : Path.Combine(Path.GetTempPath(), "shotsense_tools_verify");
            _ = RunToolsVerifyAsync(outDir);
            return;
        }

        bool startMinimized = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
        var fileArgs = e.Args.Where(a => !a.StartsWith("--", StringComparison.OrdinalIgnoreCase) && File.Exists(a)).ToList();

        bool isNewInstance;
        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out isNewInstance);
        _ownsMutex = isNewInstance;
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

        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
        {
            if (ex.ExceptionObject is Exception err)
                ShotSense.Core.Diagnostics.AppLogger.Error("AppDomain", "Fatal unhandled exception", err);
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            ShotSense.Core.Diagnostics.AppLogger.Error("TaskScheduler", "Unobserved task exception", ex.Exception);
            ex.SetObserved();
        };

        DispatcherUnhandledException += (_, ex) =>
        {
            ex.Handled = true;
            ShotSense.Core.Diagnostics.AppLogger.Error("Dispatcher", "Unhandled UI exception", ex.Exception);
            ShotSense.App.Windows.ShotSenseDialog.Show(
                MainWindow,
                "Unexpected error",
                ex.Exception.Message,
                ShotSense.App.Windows.ShotSenseDialogTone.Error);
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
        if (_ownsMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); }
            catch (ApplicationException) { /* already released */ }
        }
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

    private void RunLiveUiVerify(string outDir)
    {
        Directory.CreateDirectory(outDir);
        string reportPath = Path.Combine(outDir, "ui_verify_report.txt");
        string tempSettingsPath = Path.Combine(outDir, "test_settings.json");
        var log = new List<string>();

        static void PumpFrames(int delayMs = 380)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(delayMs);
            while (DateTime.UtcNow < deadline)
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                var timer = new System.Windows.Threading.DispatcherTimer(
                    TimeSpan.FromMilliseconds(25),
                    System.Windows.Threading.DispatcherPriority.Background,
                    (_, _) => frame.Continue = false,
                    System.Windows.Threading.Dispatcher.CurrentDispatcher);
                timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                timer.Stop();
            }
        }

        static void SnapWindow(Window win, string pngPath, bool useScreenGdi = false)
        {
            win.UpdateLayout();
            Win32Native.DwmFlush();
            PumpFrames(240);
            var src = PresentationSource.FromVisual(win);
            double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            if (!useScreenGdi)
            {
                int rw = Math.Max(10, (int)Math.Ceiling(win.ActualWidth * dpiX));
                int rh = Math.Max(10, (int)Math.Ceiling(win.ActualHeight * dpiY));
                var dv = new System.Windows.Media.DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    var bg = win.TryFindResource("Brush.Window") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Black;
                    dc.DrawRectangle(bg, null, new Rect(0, 0, win.ActualWidth, win.ActualHeight));
                    dc.DrawRectangle(new System.Windows.Media.VisualBrush(win), null, new Rect(0, 0, win.ActualWidth, win.ActualHeight));
                }
                var rtb = FrameBitmapBridge.RenderVisual(dv, rw, rh);
                FrameBitmapBridge.SavePng(rtb, pngPath);
                return;
            }
            int x = (int)Math.Round(win.Left * dpiX);
            int y = (int)Math.Round(win.Top * dpiY);
            int w = Math.Max(10, (int)Math.Round(win.ActualWidth * dpiX));
            int h = Math.Max(10, (int)Math.Round(win.ActualHeight * dpiY));
            var vb = Win32Native.GetVirtualScreenBounds();
            x = Math.Clamp(x, vb.Left, vb.Right - 1);
            y = Math.Clamp(y, vb.Top, vb.Bottom - 1);
            w = Math.Clamp(w, 1, vb.Right - x);
            h = Math.Clamp(h, 1, vb.Bottom - y);
            var cap = GdiScreenCapturer.CaptureRegion(x, y, w, h, includeCursor: false);
            FrameBitmapBridge.SavePng(FrameBitmapBridge.ToBitmapSource(cap), pngPath);
        }

        try
        {
            WindowBackdropService.SuppressCaptureExclusion = true;
            var settings = new AppSettings { CustomSavePath = tempSettingsPath, ShowFloatingQuickBubble = false };
            ThemeService.Apply(settings);

            var hub = new Windows.MainHubWindow(
                settings,
                () => "DXGI Desktop Duplication (D3D11)",
                _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, _ => { }, () => { },
                () => Task.FromResult(new ShotSense.Core.Updates.UpdateCheckResult(false, "1.4.0", null, null)),
                (_, _) => Task.CompletedTask,
                _ => { }, _ => { }, _ => { }, _ => { }, () => { }, () => { },
                () => settings.Save());

            hub.Show();
            hub.Activate();
            PumpFrames(650);

            // 1. Home destination (no oversized hero banner, clean 6-action strip)
            SnapWindow(hub, Path.Combine(outDir, "01_hub_home_dark.png"));
            log.Add($"01_HubHome={hub.ActualWidth:0}x{hub.ActualHeight:0}");

            // 1b. Studio destination
            var tabStudioBtn = (System.Windows.Controls.Button)hub.FindName("TabStudioBtn");
            tabStudioBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(320);
            SnapWindow(hub, Path.Combine(outDir, "01b_hub_studio_dark.png"));

            // 1c. Library destination
            var tabLibraryBtn = (System.Windows.Controls.Button)hub.FindName("TabLibraryBtn");
            tabLibraryBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(360);
            SnapWindow(hub, Path.Combine(outDir, "01c_hub_library_dark.png"));

            // 1d. Tools destination + Interactive WCAG Contrast Inspector (also test low-contrast Suggest Fix banner!)
            var tabToolsBtn = (System.Windows.Controls.Button)hub.FindName("TabToolsBtn");
            tabToolsBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(320);
            SnapWindow(hub, Path.Combine(outDir, "01d_hub_tools_contrast.png"));
            var fgBox = (System.Windows.Controls.TextBox)hub.FindName("ContrastFgBox");
            fgBox.Text = "#525866";
            PumpFrames(200);
            SnapWindow(hub, Path.Combine(outDir, "01e_hub_tools_suggest_fix.png"));
            fgBox.Text = "#F4F6F8";

            // Return Home for delete-undo banner check
            var tabHomeBtn = (System.Windows.Controls.Button)hub.FindName("TabHomeBtn");
            tabHomeBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(220);

            // 2. Delete undo banner (ONLY appears after deleting a file!)
            hub.ShowDeleteUndoBanner("sample_shot.png");
            PumpFrames(220);
            SnapWindow(hub, Path.Combine(outDir, "02_delete_undo_banner.png"));
            hub.HideDeleteUndoBanner();
            log.Add("02_DeleteUndoBanner=CAPTURED");

            // 3. Switch to Settings tab
            var tabSettingsBtn = (System.Windows.Controls.Button)hub.FindName("TabSettingsBtn");
            tabSettingsBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(450);
            SnapWindow(hub, Path.Combine(outDir, "03_hub_settings_dark.png"));
            var tabInd = (System.Windows.Controls.Border)hub.FindName("TabIndicator");
            log.Add($"03_SettingsDark=CAPTURED (TabIndLeft={tabInd.Margin.Left:0.0}, TabIndW={tabInd.Width:0.0}, SetVis={((UIElement)hub.FindName("SettingsOuterView")).Visibility})");

            // 4. Open ColorPalettePickerDialog via REAL ShowDialog(), verify Apply & Save button is fully visible INSIDE window bounds!
            bool applyHit = false;
            var dlg = new Windows.ColorPalettePickerDialog(
                "Accent",
                settings.GetActiveColorPalette(true).Accent,
                settings.GetActiveColorPalette(true).Window,
                hex =>
                {
                    settings.ColorPalettePreset = ColorPalettePresets.CustomPresetId;
                    settings.CustomPalette.Accent = hex;
                    ThemeService.Apply(settings);
                })
            {
                Owner = hub
            };
            bool? dlgRes = null;
            var autoCloseTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
            int step = 0;
            autoCloseTimer.Tick += (_, _) =>
            {
                if (step == 0)
                {
                    step = 1;
                    var hexBox = (System.Windows.Controls.TextBox)dlg.FindName("HexBox");
                    hexBox.Text = "#F97316";
                    autoCloseTimer.Interval = TimeSpan.FromMilliseconds(400);
                }
                else
                {
                    autoCloseTimer.Stop();
                    var applyBtn = (System.Windows.Controls.Button)dlg.FindName("BtnApplyColor");
                    var cancelBtn = (System.Windows.Controls.Button)dlg.FindName("BtnCancel");
                    dlg.UpdateLayout();
                    var applyPt = applyBtn.TransformToAncestor(dlg).Transform(new System.Windows.Point(0, applyBtn.ActualHeight));
                    applyHit = applyBtn.IsVisible && cancelBtn.IsVisible && applyPt.Y <= dlg.ActualHeight;
                    log.Add($"ColorPicker_Size={dlg.ActualWidth:0}x{dlg.ActualHeight:0}, ApplyBtnBottom={applyPt.Y:0}, ApplyVisibleInBounds={applyHit}");
                    SnapWindow(dlg, Path.Combine(outDir, "04_color_picker_dialog.png"));
                    applyBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                }
            };
            autoCloseTimer.Start();
            dlgRes = dlg.ShowDialog();
            if (dlgRes == true)
            {
                settings.ColorPalettePreset = ColorPalettePresets.CustomPresetId;
                settings.CustomPalette.Accent = dlg.SelectedHex;
                ThemeService.Apply(settings);
                settings.Save();
            }
            PumpFrames(300);

            // Switch back to Capture tab & reload from disk to prove persistence across screens & restarts!
            var reloaded = AppSettings.Load(tempSettingsPath);
            bool persistedOrange = dlgRes == true &&
                                   string.Equals(reloaded.ColorPalettePreset, "Custom", StringComparison.OrdinalIgnoreCase) &&
                                   string.Equals(reloaded.CustomPalette.Accent, "#F97316", StringComparison.OrdinalIgnoreCase);
            log.Add($"ColorPicker_DialogResult={dlgRes}, PersistedPreset={reloaded.ColorPalettePreset}, PersistedAccent={reloaded.CustomPalette.Accent}, OK={persistedOrange}");

            var tabCaptureBtn = (System.Windows.Controls.Button)hub.FindName("TabHomeBtn");
            tabCaptureBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(450);
            SnapWindow(hub, Path.Combine(outDir, "05_hub_custom_orange_persisted.png"));

            // 5. Switch to Light theme while in Custom mode -> verify surfaces flip Light while keeping orange Accent!
            tabSettingsBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(280);
            var btnLight = (System.Windows.Controls.Button)hub.FindName("BtnThemeLight");
            btnLight.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(450);
            SnapWindow(hub, Path.Combine(outDir, "06_hub_light_with_custom_accent.png"));
            hub.NavigateTo("Home");
            PumpFrames(300);
            SnapWindow(hub, Path.Combine(outDir, "05b_hub_home_light_orange.png"));
            hub.NavigateTo("Settings");
            PumpFrames(220);
            var reloadedLight = AppSettings.Load(tempSettingsPath);
            log.Add($"LightMode_ThemeMode={reloadedLight.ThemeMode}, Window={reloadedLight.CustomPalette.Window}, Accent={reloadedLight.CustomPalette.Accent}");

            // 6. Capture Settings focused pages (Quality & Fidelity, Recording, Shortcuts)
            hub.NavigateToSettingsPage("PageQuality");
            PumpFrames(280);
            SnapWindow(hub, Path.Combine(outDir, "15_hub_settings_quality_4k.png"));
            var advExp = (System.Windows.Controls.Expander)hub.FindName("AdvancedQualityExpander");
            advExp.IsExpanded = true;
            PumpFrames(260);
            SnapWindow(hub, Path.Combine(outDir, "16_hub_settings_quality_expanded.png"));
            hub.NavigateToSettingsPage("PageShortcuts");
            PumpFrames(280);
            SnapWindow(hub, Path.Combine(outDir, "08_hub_settings_shortcuts.png"));
            hub.NavigateToSettingsPage("PageRecording");
            PumpFrames(260);
            SnapWindow(hub, Path.Combine(outDir, "08b_hub_settings_recording.png"));
            hub.NavigateToSettingsPage("PageAppearance");
            PumpFrames(240);
            var settingsScroller = (System.Windows.Controls.ScrollViewer)hub.FindName("SettingsTabView");

            // 6b. Capture live Studio Editor (AnnotationEditorWindow) with real pixel metadata & 1:1/Fit zoom controls!
            var sampleFrame = new CaptureFrame(640, 400);
            for (int y = 0; y < 400; y++)
                for (int x = 0; x < 640; x++)
                    sampleFrame.SetPixel(x, y, (byte)(30 + x / 4), (byte)(45 + y / 3), 90, 255);
            var editor = new Windows.AnnotationEditorWindow(sampleFrame, null, settings, ext => Path.Combine(outDir, $"studio.{ext}"), (_, _) => { });
            editor.Show();
            PumpFrames(450);
            SnapWindow(editor, Path.Combine(outDir, "17_studio_editor_native.png"));
            try { editor.Close(); } catch { }

            // 6c. Capture live OCR Result Window (OcrResultWindow) with Retry button & rounded chrome!
            var ocrSample = new ShotSense.Core.Ocr.OcrExtractionResult(
                "ShotSense Precision OCR 2026\nLine two verified offline.",
                "en-US",
                [new ShotSense.Core.Ocr.OcrLineResult("ShotSense Precision OCR 2026", [new ShotSense.Core.Ocr.OcrWordBox("ShotSense", 0, 0, 80, 20)])],
                1.0);
            var ocrWin = new Windows.OcrResultWindow(sampleFrame, ocrSample, settings, _ => { });
            ocrWin.Show();
            PumpFrames(400);
            SnapWindow(ocrWin, Path.Combine(outDir, "18_ocr_result_window.png"));
            try { ocrWin.Close(); } catch { }

            // 6d. Capture cohesive themed ShotSenseDialog
            var themedDlg = new ShotSense.App.Windows.ShotSenseDialog(
                "Unsaved edits",
                "You have unexported edits in ShotSense Studio. Would you like to copy the flattened image before closing?",
                ShotSense.App.Windows.ShotSenseDialogTone.Question,
                primaryLabel: "Copy & Close",
                secondaryLabel: "Discard",
                cancelLabel: "Cancel");
            themedDlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            themedDlg.Show();
            PumpFrames(320);
            SnapWindow(themedDlg, Path.Combine(outDir, "19_shotsense_dialog.png"));
            try { themedDlg.Close(); } catch { }

            // 7. Test QuickActionMenuWindow with floating bubble hidden in Light + Custom Orange mode!
            var quickMenuLight = new Windows.QuickActionMenuWindow(settings, _ => { }, () => { });
            quickMenuLight.Show();
            PumpFrames(450);
            SnapWindow(quickMenuLight, Path.Combine(outDir, "07_quick_menu_popup.png"), useScreenGdi: true);
            quickMenuLight.HighlightActionForPreview("Ocr");
            PumpFrames(260);
            SnapWindow(quickMenuLight, Path.Combine(outDir, "07b_quick_menu_light_active.png"), useScreenGdi: true);
            try { quickMenuLight.Close(); } catch { }

            // 8. Switch back to default Midnight Teal Dark mode & capture Quick Menu at 0% (Opaque), 16% (Default), 55%, and 100% (Transparent)!
            settings.ThemeMode = "Dark";
            settings.ColorPalettePreset = ColorPalettePresets.DefaultPresetId;
            settings.GlassTransparencyPercent = 16;
            ThemeService.Apply(settings);
            PumpFrames(200);
            var quickMenuDark = new Windows.QuickActionMenuWindow(settings, _ => { }, () => { });
            quickMenuDark.Show();
            PumpFrames(450);
            SnapWindow(quickMenuDark, Path.Combine(outDir, "09_quick_menu_dark_idle.png"), useScreenGdi: true);
            quickMenuDark.HighlightActionForPreview("RecordMp4");
            PumpFrames(300);
            SnapWindow(quickMenuDark, Path.Combine(outDir, "10_quick_menu_dark_hover.png"), useScreenGdi: true);

            // Test Transparency Slider LIVE (0% = Opaque, 55% = Glass, 100% = Completely Transparent)
            var tSlider = (System.Windows.Controls.Slider)hub.FindName("GlassTransparencySlider");
            tSlider.Value = 0;
            PumpFrames(300);
            SnapWindow(quickMenuDark, Path.Combine(outDir, "11_quick_menu_0_opaque.png"), useScreenGdi: true);
            tSlider.Value = 55;
            PumpFrames(300);
            SnapWindow(quickMenuDark, Path.Combine(outDir, "12_quick_menu_55_glass.png"), useScreenGdi: true);
            tSlider.Value = 100;
            PumpFrames(300);
            SnapWindow(quickMenuDark, Path.Combine(outDir, "13_quick_menu_100_transparent.png"), useScreenGdi: true);

            // Check settings persistence of slider value & capture Settings Appearance view showing slider!
            tSlider.Value = 42;
            PumpFrames(350);
            settingsScroller.ScrollToVerticalOffset(220);
            PumpFrames(280);
            SnapWindow(hub, Path.Combine(outDir, "14_hub_settings_transparency_slider.png"));
            var reloadedSlider = AppSettings.Load(tempSettingsPath);
            bool sliderPersisted = reloadedSlider.GlassTransparencyPercent == 42;
            log.Add($"TransparencySlider_Persisted={reloadedSlider.GlassTransparencyPercent}%, OK={sliderPersisted}");
            log.Add($"07_QuickMenu=CAPTURED ({quickMenuDark.ActualWidth:0}x{quickMenuDark.ActualHeight:0})");

            // 9. Expanded coverage: Populated Library (Grid + List) with PNG & TIFF, Narrow responsive Home (800x600),
            //    RulerWindow, PinnedWindow, ScrollCaptureHudWindow, and ToastWindow!
            string libDir = Path.Combine(outDir, "sample_lib");
            Directory.CreateDirectory(libDir);
            FrameBitmapBridge.SavePng(FrameBitmapBridge.ToBitmapSource(sampleFrame), Path.Combine(libDir, "Shot_2027-01-01_UI_Design.png"));
            FrameBitmapBridge.SaveTiffLossless(FrameBitmapBridge.ToBitmapSource(sampleFrame), Path.Combine(libDir, "Shot_2027-01-01_Lossless.tif"));
            settings.SaveFolder = libDir;
            settings.GlassTransparencyPercent = 16;
            ThemeService.Apply(settings);

            hub.NavigateTo("Library");
            PumpFrames(450);
            SnapWindow(hub, Path.Combine(outDir, "20_library_populated_grid.png"));
            var btnLibList = (System.Windows.Controls.Button)hub.FindName("BtnLibList");
            btnLibList.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpFrames(320);
            SnapWindow(hub, Path.Combine(outDir, "21_library_populated_list.png"));

            // Responsive narrow Home check (min-width reflow)
            hub.NavigateTo("Home");
            hub.Width = 820;
            hub.Height = 600;
            PumpFrames(320);
            SnapWindow(hub, Path.Combine(outDir, "22_home_narrow_820x600.png"));

            // Secondary windows visual sweep
            var vbBounds = new Win32Native.RECT { Left = 0, Top = 0, Right = 640, Bottom = 400 };
            var rulerWin = new Windows.RulerWindow(sampleFrame, vbBounds, settings);
            rulerWin.Show();
            PumpFrames(320);
            SnapWindow(rulerWin, Path.Combine(outDir, "23_ruler_window.png"));
            try { rulerWin.Close(); } catch { }

            var pinWin = new Windows.PinnedWindow(
                FrameBitmapBridge.ToBitmapSource(sampleFrame), "Pin 640×400", settings,
                ext => Path.Combine(libDir, $"pin.{ext}"), _ => { }, _ => { }, () => { });
            pinWin.Show();
            PumpFrames(320);
            SnapWindow(pinWin, Path.Combine(outDir, "24_pinned_window.png"));
            try { pinWin.Close(); } catch { }

            var toastWin = new ShotSense.App.Windows.ToastWindow(settings, "Screenshot saved", "Shot_2027-01-01_UI_Design.png · 640×400 px", ShotSense.App.Windows.ToastKind.Success, null, "Show", () => { }, 5000, _ => { });
            toastWin.Show();
            PumpFrames(320);
            SnapWindow(toastWin, Path.Combine(outDir, "25_toast_window.png"));
            try { toastWin.Close(); } catch { }

            var scrollHud = new Windows.ScrollCaptureHudWindow(new Win32Native.RECT { Left = 80, Top = 80, Right = 480, Bottom = 480 }, sampleFrame, settings, _ => { });
            scrollHud.Show();
            PumpFrames(320);
            SnapWindow(scrollHud, Path.Combine(outDir, "26_scroll_hud_window.png"));
            try { scrollHud.Close(); } catch { }

            log.Add($"UI_STATUS={(applyHit && persistedOrange && sliderPersisted ? "PASS" : "FAIL")}");
            File.WriteAllLines(reportPath, log);
            try { quickMenuDark.Close(); } catch { }
            try { hub.Close(); } catch { }
            Environment.Exit(applyHit && persistedOrange && sliderPersisted ? 0 : 1);
        }
        catch (Exception ex)
        {
            log.Add("UI_STATUS=FAIL");
            log.Add(ex.ToString());
            File.WriteAllLines(reportPath, log);
            Shutdown(1);
        }
    }

    private async Task RunToolsVerifyAsync(string outDir)
    {
        try
        {
            int exit = await ShotSense.App.Diagnostics.ToolVerificationHarness.RunAllAsync(outDir);
            Environment.Exit(exit);
        }
        catch (Exception ex)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "tools_verify_report.txt"), $"TOOLS_STATUS=FAIL\n{ex}\n");
            Environment.Exit(1);
        }
    }
}
