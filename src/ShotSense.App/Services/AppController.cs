using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ShotSense.App.Rendering;
using ShotSense.App.Windows;
using ShotSense.Core.Capture;
using ShotSense.Core.Diagnostics;
using ShotSense.Core.Media;
using ShotSense.Core.Native;
using ShotSense.Core.Ocr;
using ShotSense.Core.Settings;
using ShotSense.Core.Updates;

namespace ShotSense.App.Services;

/// <summary>
/// Central application coordinator managing the themed WPF tray menu, rebindable Win32 hotkeys,
/// off-UI DXGI/GDI screen capture (<150ms target), recovery buffer, pins, recordings, and tools.
/// </summary>
public sealed class AppController : IDisposable
{
    private const int HotkeyBase = 9000;
    private static readonly (int Id, string Key)[] HotkeyBindings =
    [
        (HotkeyBase + 1, "Region"),
        (HotkeyBase + 2, "Window"),
        (HotkeyBase + 3, "Ocr"),
        (HotkeyBase + 4, "RecordMp4"),
        (HotkeyBase + 5, "ColorPicker"),
        (HotkeyBase + 6, "Ruler"),
        (HotkeyBase + 7, "Scroll"),
        (HotkeyBase + 8, "Fullscreen"),
        (HotkeyBase + 9, "RecordGif"),
        (HotkeyBase + 10, "TogglePinClickThrough"),
        (HotkeyBase + 11, "QuickMenu")
    ];

    private static readonly HashSet<string> SupportedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".webp", ".ico", ".gif"
    };

    private static readonly string OpenQueuePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ShotSense",
        "open_queue.txt");

    private readonly AppSettings _settings;
    private readonly ToastService _toasts;
    private readonly List<PinnedWindow> _pins = [];
    private readonly List<RecentCaptureEntry> _recent = [];
    private PendingDeletedFile? _pendingDelete;
    private DxgiScreenCapturer? _backendProbe;
    private MainHubWindow? _hub;
    private QuickBubbleWindow? _bubble;
    private QuickActionMenuWindow? _quickMenu;
    private NotifyIcon? _trayIcon;
    private HwndSource? _hotkeyHost;
    private bool _captureInProgress;

    private sealed record PendingDeletedFile(string OriginalPath, string StagedPath, RecentCaptureEntry Entry);

    public AppController()
    {
        _settings = AppSettings.Load();
        _toasts = new ToastService(_settings);
    }

    public void Initialize(bool startMinimized)
    {
        ThemeService.Apply(_settings);
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

        try { _backendProbe = new DxgiScreenCapturer(); }
        catch { _backendProbe = null; }

        _hub = new MainHubWindow(
            _settings,
            () => _backendProbe?.ActiveBackend ?? "Win32 GDI BitBlt",
            StartOverlayCapture,
            CaptureFullScreen,
            OpenRuler,
            OpenColorPicker,
            RestoreLastCapture,
            OpenExternalFileDialog,
            OpenExternalFile,
            () => SummonQuickMenu(null),
            CheckForUpdatesAsync,
            DownloadAndInstallUpdateAsync,
            OpenRecentFile,
            PinRecentFile,
            CopyRecentFile,
            DeleteRecentFile,
            RestorePendingDeletedFile,
            FinalizePendingDeletedFile,
            () =>
            {
                _settings.Save();
                ReRegisterHotkeys();
                ApplyCaptureExclusionToAllWindows();
                SyncQuickBubble();
                _toasts.Show("Preferences saved", "Settings and global shortcuts updated.");
            },
            RenameRecentEntry);

        InitTrayIcon();
        RegisterHotkeyHost();
        ReRegisterHotkeys();
        LoadExistingRecentFiles();
        SyncQuickBubble();

        // Pre-warm HLSL glass shader off the UI thread so the very first capture has zero shader-compile stall!
        _ = Task.Run(() => _ = LiquidGlassShaderEffect.IsSupported);

        if (_settings.CheckUpdatesOnStartup)
            _ = CheckForUpdatesSilentlyOnStartupAsync();

        if (!startMinimized)
            _hub.Show();
        else
            _toasts.Show("ShotSense is ready", $"Press {_settings.GetHotkey("Region")} to capture.", ToastKind.Info);
    }

    private void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => ThemeService.Apply(_settings));
        }
    }

    private void ApplyCaptureExclusionToAllWindows()
    {
        if (_hub is not null)
            WindowBackdropService.SetExcludedFromCapture(_hub, _settings.ExcludeOwnUiFromCapture);
        if (_bubble is not null)
            WindowBackdropService.SetExcludedFromCapture(_bubble, _settings.ExcludeOwnUiFromCapture);
        foreach (var pin in _pins)
            WindowBackdropService.SetExcludedFromCapture(pin, _settings.ExcludeOwnUiFromCapture);
    }

    private void SyncQuickBubble()
    {
        if (_settings.ShowFloatingQuickBubble)
        {
            if (_bubble is null)
            {
                _bubble = new QuickBubbleWindow(
                    _settings,
                    pt => SummonQuickMenu(pt),
                    ShowHub,
                    () =>
                    {
                        _settings.ShowFloatingQuickBubble = false;
                        _settings.Save();
                        SyncQuickBubble();
                        _toasts.Show("Quick bubble hidden", $"Press {_settings.GetHotkey("QuickMenu")} or re-enable in Settings.", ToastKind.Info, durationMs: 3200);
                    });
                _bubble.Show();
            }
            else if (!_bubble.IsVisible)
            {
                _bubble.Show();
            }
            WindowBackdropService.SetExcludedFromCapture(_bubble, _settings.ExcludeOwnUiFromCapture);
        }
        else if (_bubble is not null)
        {
            _bubble.Close();
            _bubble = null;
        }
    }

    public void SummonQuickMenu(System.Windows.Point? anchorScreenPx)
    {
        if (_quickMenu is not null)
        {
            _quickMenu.Close();
            _quickMenu = null;
            return;
        }

        _quickMenu = new QuickActionMenuWindow(
            _settings,
            actionId =>
            {
                switch (actionId)
                {
                    case "Region": StartOverlayCapture(CaptureMode.Region); break;
                    case "Window": StartOverlayCapture(CaptureMode.Window); break;
                    case "Fullscreen": CaptureFullScreen(); break;
                    case "Scroll": StartOverlayCapture(CaptureMode.ScrollRegion); break;
                    case "RecordMp4": StartOverlayCapture(CaptureMode.RecordMp4); break;
                    case "RecordGif": StartOverlayCapture(CaptureMode.RecordGif); break;
                    case "Ocr": StartOverlayCapture(CaptureMode.Ocr); break;
                    case "Ruler": OpenRuler(); break;
                    case "ColorPicker": OpenColorPicker(); break;
                    case "OpenFile": OpenExternalFileDialog(); break;
                }
            },
            ShowHub,
            anchorScreenPx,
            ShowHubSettings);
        _quickMenu.Closed += (_, _) => _quickMenu = null;
        _quickMenu.Show();
    }

    private void InitTrayIcon()
    {
        _trayIcon = new NotifyIcon
        {
            Icon = FrameBitmapBridge.LoadAppIcon(),
            Text = "ShotSense — Capture, Edit & Record",
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowHub();
        _trayIcon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(ShowThemedTrayMenu);
        };
    }

    /// <summary>
    /// Displays a custom Liquid Glass WPF ContextMenu styled with ShotSense's active Light/Dark theme
    /// (replaces the unstyled WinForms ContextMenuStrip).
    /// </summary>
    private void ShowThemedTrayMenu()
    {
        var menu = new System.Windows.Controls.ContextMenu();
        menu.Items.Add(MakeTrayItem("Quick Screen Menu", _settings.GetHotkey("QuickMenu"), () => SummonQuickMenu(null)));
        menu.Items.Add(MakeTrayItem("Open ShotSense Home", null, ShowHub));
        menu.Items.Add(MakeTrayItem("Open File...", "Ctrl+O", OpenExternalFileDialog));
        menu.Items.Add(MakeTrayItem("Settings...", null, ShowHubSettings));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeTrayItem("Region Capture", _settings.GetHotkey("Region"), () => StartOverlayCapture(CaptureMode.Region)));
        menu.Items.Add(MakeTrayItem("Window Capture", _settings.GetHotkey("Window"), () => StartOverlayCapture(CaptureMode.Window)));
        menu.Items.Add(MakeTrayItem("Full Screen", _settings.GetHotkey("Fullscreen"), CaptureFullScreen));
        menu.Items.Add(MakeTrayItem("Scroll Capture", _settings.GetHotkey("Scroll"), () => StartOverlayCapture(CaptureMode.ScrollRegion)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeTrayItem("Record MP4 (lossy)", _settings.GetHotkey("RecordMp4"), () => StartOverlayCapture(CaptureMode.RecordMp4)));
        menu.Items.Add(MakeTrayItem("Record GIF (lossy)", _settings.GetHotkey("RecordGif"), () => StartOverlayCapture(CaptureMode.RecordGif)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeTrayItem("OCR Text Snip", _settings.GetHotkey("Ocr"), () => StartOverlayCapture(CaptureMode.Ocr)));
        menu.Items.Add(MakeTrayItem("Ruler & Caliper", _settings.GetHotkey("Ruler"), OpenRuler));
        menu.Items.Add(MakeTrayItem("Colour Picker", _settings.GetHotkey("ColorPicker"), OpenColorPicker));
        menu.Items.Add(new Separator());
        if (CaptureRecoveryStore.HasRecoverableCapture)
            menu.Items.Add(MakeTrayItem("Restore Last Capture", null, RestoreLastCapture));
        if (_pins.Any(p => p.IsClickThrough))
            menu.Items.Add(MakeTrayItem("Unlock Click-Through Pins", _settings.GetHotkey("TogglePinClickThrough"), UnlockAllClickThroughPins));
        menu.Items.Add(MakeTrayItem("Close All Pins", null, CloseAllPins));
        menu.Items.Add(MakeTrayItem("Check for Updates...", null, () => { ShowHub(); _ = CheckForUpdatesFromTrayAsync(); }));
        menu.Items.Add(MakeTrayItem("Open Captures Folder", null, () =>
        {
            try
            {
                Directory.CreateDirectory(_settings.SaveFolder);
                Process.Start(new ProcessStartInfo("explorer.exe", _settings.SaveFolder) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Tray", $"Failed opening captures folder: {ex.Message}");
                _toasts.Show("Could not open folder", ex.Message, ToastKind.Warning);
            }
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeTrayItem("Exit ShotSense", null, () => System.Windows.Application.Current.Shutdown()));

        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private static System.Windows.Controls.MenuItem MakeTrayItem(string header, string? gesture, Action onClick)
    {
        var item = new System.Windows.Controls.MenuItem
        {
            Header = header,
            InputGestureText = gesture ?? string.Empty
        };
        item.Click += (_, _) => onClick();
        return item;
    }

    private void RegisterHotkeyHost()
    {
        var parameters = new HwndSourceParameters("ShotSenseHotkeyHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hotkeyHost = new HwndSource(parameters);
        _hotkeyHost.AddHook(HotkeyWndProc);
    }

    private void ReRegisterHotkeys()
    {
        if (_hotkeyHost is null) return;
        nint hwnd = _hotkeyHost.Handle;

        foreach (var (id, _) in HotkeyBindings)
            Win32Native.UnregisterHotKey(hwnd, id);

        var conflicts = new List<string>();
        var blockedKeys = new List<string>();
        foreach (var (id, key) in HotkeyBindings)
        {
            string chord = _settings.GetHotkey(key);
            if (string.IsNullOrWhiteSpace(chord)) continue;
            if (DisplayTopology.TryParseHotkey(chord, out uint mods, out uint vk))
            {
                if (!Win32Native.RegisterHotKey(hwnd, id, mods, vk))
                {
                    conflicts.Add($"{key} ({chord})");
                    blockedKeys.Add(key);
                }
            }
        }

        _hub?.ReportHotkeyRegistrationIssues(blockedKeys);
        if (conflicts.Count > 0)
        {
            string msg = $"Shortcut clash: {string.Join(", ", conflicts)}";
            AppLogger.Warn("Hotkeys", msg);
            _hub?.SetStatus(msg);
            _toasts.Show("Shortcut clash detected", string.Join(", ", conflicts), ToastKind.Warning, durationMs: 4200);
        }
        else
        {
            _hub?.SetStatus("All global shortcuts active with zero clashes");
        }
    }

    private string CurrentAppVersion =>
        typeof(AppController).Assembly.GetName().Version?.ToString(3) ?? "1.4.1";

    private async Task<UpdateCheckResult> CheckForUpdatesAsync() =>
        await UpdateService.CheckForUpdatesAsync(_settings.UpdateRepo, CurrentAppVersion);

    private async Task CheckForUpdatesSilentlyOnStartupAsync()
    {
        await Task.Delay(3000);
        var res = await CheckForUpdatesAsync();
        if (res.UpdateAvailable && res.LatestRelease is not null)
        {
            _hub?.NotifyUpdateAvailable(res);
            _toasts.Show("Update available", $"ShotSense v{res.LatestRelease.NormalizedVersion} is ready.", ToastKind.Info, actionLabel: "Open", onAction: ShowHub, durationMs: 4500);
        }
    }

    private async Task CheckForUpdatesFromTrayAsync()
    {
        var res = await CheckForUpdatesAsync();
        if (res.UpdateAvailable && res.LatestRelease is not null)
        {
            _hub?.NotifyUpdateAvailable(res);
            _toasts.Show("Update available", $"v{res.LatestRelease.NormalizedVersion} ready in Settings.", ToastKind.Info, actionLabel: "Open", onAction: ShowHub, durationMs: 4200);
        }
        else if (res.ErrorMessage is null)
        {
            _toasts.Show("Up to date", $"Running ShotSense v{CurrentAppVersion}", ToastKind.Success);
        }
        else
        {
            _toasts.Show("Update check failed", res.ErrorMessage, ToastKind.Warning, durationMs: 4000);
        }
    }

    private async Task DownloadAndInstallUpdateAsync(UpdateReleaseInfo release, IProgress<double> progress)
    {
        string installerPath = await UpdateService.DownloadAndVerifyInstallerAsync(release, progress);
        UpdateService.LaunchInstallerAndExit(installerPath, () => System.Windows.Application.Current.Shutdown());
    }

    private nint HotkeyWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_HOTKEY)
        {
            handled = true;
            int id = wParam.ToInt32();
            switch (id - HotkeyBase)
            {
                case 1: StartOverlayCapture(CaptureMode.Region); break;
                case 2: StartOverlayCapture(CaptureMode.Window); break;
                case 3: StartOverlayCapture(CaptureMode.Ocr); break;
                case 4: StartOverlayCapture(CaptureMode.RecordMp4); break;
                case 5: OpenColorPicker(); break;
                case 6: OpenRuler(); break;
                case 7: StartOverlayCapture(CaptureMode.ScrollRegion); break;
                case 8: CaptureFullScreen(); break;
                case 9: StartOverlayCapture(CaptureMode.RecordGif); break;
                case 10: UnlockAllClickThroughPins(); break;
                case 11: SummonQuickMenu(null); break;
            }
        }
        return 0;
    }

    private void UnlockAllClickThroughPins()
    {
        int count = 0;
        foreach (var pin in _pins)
        {
            if (pin.IsClickThrough)
            {
                pin.SetClickThrough(false);
                count++;
            }
        }
        if (count > 0)
            _toasts.Show("Pins unlocked", $"Restored interaction on {count} pinned capture(s).", ToastKind.Info);
    }

    public void ActivateHubFromExternalLaunch()
    {
        if (DrainQueuedExternalFiles())
            return;

        if (_hub is null) return;
        if (!_hub.IsVisible)
            _hub.Show();
        if (_hub.WindowState == WindowState.Minimized)
            _hub.WindowState = WindowState.Normal;

        // Reliable foreground activation when waking from tray
        bool prevTop = _hub.Topmost;
        _hub.Topmost = true;
        _hub.Activate();
        _hub.Focus();
        _hub.Topmost = prevTop;
    }

    public static void QueueExternalFileForRunningInstance(string filePath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(OpenQueuePath)!);
            File.AppendAllLines(OpenQueuePath, [Path.GetFullPath(filePath)]);
        }
        catch { }
    }

    private bool DrainQueuedExternalFiles()
    {
        try
        {
            if (!File.Exists(OpenQueuePath)) return false;
            var lines = File.ReadAllLines(OpenQueuePath)
                .Where(l => !string.IsNullOrWhiteSpace(l) && File.Exists(l.Trim()))
                .Select(l => l.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            File.Delete(OpenQueuePath);
            if (lines.Count == 0) return false;
            foreach (var file in lines)
                OpenExternalFile(file);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void OpenExternalFileDialog()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Open Image or Video in ShotSense",
            Multiselect = true,
            Filter = "All Supported Media (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico;*.gif;*.mp4)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico;*.gif;*.mp4|Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico|Videos & GIF (*.mp4;*.gif)|*.mp4;*.gif|All Files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            foreach (var file in dlg.FileNames)
                OpenExternalFile(file);
        }
    }

    public void OpenExternalFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        string full = Path.GetFullPath(path);
        string ext = Path.GetExtension(full).ToLowerInvariant();
        string kind = ext.TrimStart('.').ToUpperInvariant() switch
        {
            "JPEG" => "JPG",
            "TIFF" => "TIF",
            var k => k
        };

        if (SupportedImageExtensions.Contains(ext))
        {
            var bmp = LoadBitmapUnlocked(full);
            if (bmp is null)
            {
                _toasts.Show("Could not open image", Path.GetFileName(full), ToastKind.Warning, durationMs: 3200);
                return;
            }
            var thumb = MakeThumbnail(bmp, _settings.ActiveThumbnailProfile.DecodePixelWidth);
            _settings.RememberExternalFile(full);
            _settings.Save();
            AddRecentEntry(full, kind, thumb);
            OpenStudioEditor(FrameBitmapBridge.FromBitmapSource(bmp), null);
            _toasts.Show("Opened in Studio", $"{Path.GetFileName(full)} · {bmp.PixelWidth}×{bmp.PixelHeight} px", ToastKind.Success, durationMs: 2400);
            _hub?.SetStatus($"Opened {Path.GetFileName(full)} in Studio");
        }
        else if (ext == ".mp4")
        {
            _settings.RememberExternalFile(full);
            _settings.Save();
            AddRecentEntry(full, "MP4", null);
            try
            {
                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true });
                _toasts.Show("Opened video", Path.GetFileName(full), ToastKind.Info, durationMs: 2200);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Media", $"Failed opening video {full}: {ex.Message}");
                _toasts.Show("Could not open video", ex.Message, ToastKind.Warning, durationMs: 3200);
            }
        }
        else
        {
            _toasts.Show("Unsupported file", $"{Path.GetFileName(full)} is not a supported image or MP4.", ToastKind.Warning, durationMs: 3000);
        }
    }

    private void ShowHub() => ActivateHubFromExternalLaunch();

    private void ShowHubSettings()
    {
        ActivateHubFromExternalLaunch();
        _hub?.NavigateTo("Settings");
    }

    /// <summary>
    /// Fast <150ms target desktop snapshot: hides hub synchronously, flushes DWM once (~8-16ms instead of 140ms),
    /// and captures + enumerates windows off the UI thread!
    /// </summary>
    private async Task PrepareDesktopSnapshotAsync(Action<CaptureFrame, Win32Native.RECT, IReadOnlyList<WindowTarget>> onReady)
    {
        if (_captureInProgress) return;
        _captureInProgress = true;

        bool hubWasVisible = _hub?.IsVisible == true;
        nint hubHwnd = _hub is null ? 0 : new WindowInteropHelper(_hub).Handle;
        if (hubWasVisible) _hub!.Hide();

        try
        {
            if (_settings.CaptureDelaySeconds > 0)
                await Task.Delay(_settings.CaptureDelaySeconds * 1000);
            else
            {
                Win32Native.DwmFlush();
                Win32Native.DwmFlush(); // 2 vsyncs (~16ms at 120Hz) ensures hidden Hub is fully gone from DWM desktop
            }

            var captured = await Task.Run(() =>
            {
                var virtualBounds = Win32Native.GetVirtualScreenBounds();
                var windows = WindowEnumerator.EnumerateVisibleWindows(hubHwnd == 0 ? null : hubHwnd);
                bool forceGdi = _settings.ActiveCaptureProfile.ForceGdi;
                var frame = (!forceGdi && _backendProbe is not null)
                    ? _backendProbe.CaptureRegion(
                        virtualBounds.Left, virtualBounds.Top, virtualBounds.Width, virtualBounds.Height,
                        includeCursor: false,
                        timeoutMs: _settings.ActiveCaptureProfile.StrictDxgi ? 120u : 80u,
                        allowCachedTimeoutFrame: false)
                    : GdiScreenCapturer.CaptureRegion(virtualBounds.Left, virtualBounds.Top, virtualBounds.Width, virtualBounds.Height);
                return (frame, virtualBounds, windows);
            });

            onReady(captured.frame, captured.virtualBounds, captured.windows);
        }
        finally
        {
            _captureInProgress = false;
            if (hubWasVisible && _hub is not null)
            {
                _hub.RefreshRecoveryBanner();
                _hub.Show();
                _hub.Activate();
            }
        }
    }

    public async void StartOverlayCapture(CaptureMode mode)
    {
        if (_captureInProgress) return;
        await PrepareDesktopSnapshotAsync((frame, bounds, windows) =>
        {
            var overlay = new CaptureOverlayWindow(frame, bounds, windows, mode, _settings);
            if (overlay.ShowDialog() != true || overlay.Result is null)
                return;

            var res = overlay.Result;
            if (res.Action == "Full")
            {
                HandleFullCapture(res.Frame, bounds, res.FlattenedBitmap);
                return;
            }

            switch (mode)
            {
                case CaptureMode.Ocr:
                    _ = RunOcrAndShowAsync(res.Frame);
                    return;
                case CaptureMode.ScrollRegion:
                    var scrollHud = new ScrollCaptureHudWindow(res.ScreenRect, res.Frame, _settings, stitched =>
                    {
                        _toasts.Show("Scroll capture complete", $"{stitched.Width}×{stitched.Height} px stitched.");
                        OpenStudioEditor(stitched, null);
                    });
                    scrollHud.Show();
                    return;
                case CaptureMode.RecordMp4:
                    StartRecording(res.ScreenRect, RecordingFormat.Mp4);
                    return;
                case CaptureMode.RecordGif:
                    StartRecording(res.ScreenRect, RecordingFormat.Gif);
                    return;
            }

            switch (res.Action)
            {
                case "Copy":
                {
                    var scaled = ApplyResolutionTarget(res.FlattenedBitmap, res.ScreenRect, isFullScreen: false);
                    if (!FrameBitmapBridge.TryCopyToClipboard(scaled, out string? clipErr))
                        _toasts.Show("Clipboard busy", clipErr ?? "Could not copy image.", ToastKind.Warning);
                    if (_settings.CopyAutoSaves)
                    {
                        _ = SaveCaptureAsync(scaled, "Shot", alsoCopied: clipErr is null);
                    }
                    else if (clipErr is null)
                    {
                        _hub?.SetStatus($"Copied {scaled.PixelWidth}×{scaled.PixelHeight} ({_settings.ActiveResolutionProfile.ShortLabel})");
                        _toasts.Show("Copied to clipboard", $"{scaled.PixelWidth}×{scaled.PixelHeight} px · {_settings.ActiveResolutionProfile.ShortLabel}");
                    }
                    break;
                }

                case "Save":
                {
                    var scaled = ApplyResolutionTarget(res.FlattenedBitmap, res.ScreenRect, isFullScreen: false);
                    bool copied = _settings.AutoCopyToClipboard && FrameBitmapBridge.TryCopyToClipboard(scaled, out _);
                    _ = SaveCaptureAsync(scaled, "Shot", alsoCopied: copied);
                    break;
                }

                case "Pin":
                {
                    var scaled = ApplyResolutionTarget(res.FlattenedBitmap, res.ScreenRect, isFullScreen: false);
                    PinBitmap(scaled, $"Pin {scaled.PixelWidth}×{scaled.PixelHeight}");
                    bool copied = _settings.AutoCopyToClipboard && FrameBitmapBridge.TryCopyToClipboard(scaled, out _);
                    _toasts.Show("Pinned above windows", copied ? $"{scaled.PixelWidth}×{scaled.PixelHeight} px · copied" : $"{scaled.PixelWidth}×{scaled.PixelHeight} px");
                    break;
                }

                case "Ocr":
                    var flatFrame = FrameBitmapBridge.FromBitmapSource(res.FlattenedBitmap);
                    _ = RunOcrAndShowAsync(flatFrame);
                    break;

                case "Expand":
                    OpenStudioEditor(res.Frame, res.Annotations);
                    break;
            }
        });
    }

    public async void CaptureFullScreen()
    {
        if (_captureInProgress) return;
        await PrepareDesktopSnapshotAsync((frame, bounds, windows) =>
        {
            _ = windows;
            CaptureRecoveryStore.SaveAsync(frame, $"Full {frame.Width}x{frame.Height}");
            var scaled = ApplyResolutionTarget(frame, bounds, isFullScreen: true);
            var bmp = FrameBitmapBridge.ToBitmapSource(scaled);
            if (_settings.PreserveDpiMetadata)
            {
                var mon = DisplayTopology.GetMonitorInfoForPoint(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                bmp = FrameBitmapBridge.RetagDpi(bmp, mon.DpiScaleX * 96.0, mon.DpiScaleY * 96.0);
            }
            bool copied = _settings.AutoCopyToClipboard && FrameBitmapBridge.TryCopyToClipboard(bmp, out _);
            _ = SaveCaptureAsync(bmp, "Full", alsoCopied: copied);
        });
    }

    private void HandleFullCapture(CaptureFrame frame, Win32Native.RECT bounds, BitmapSource bmp)
    {
        var profile = _settings.ActiveResolutionProfile;
        var mon = DisplayTopology.GetMonitorInfoForPoint(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        var (tw, th) = QualityProfiles.ResolveScreenshotSize(bmp.PixelWidth, bmp.PixelHeight, mon.MonitorRect.Width, mon.MonitorRect.Height, profile, isFullScreen: true);
        if (tw != bmp.PixelWidth || th != bmp.PixelHeight)
        {
            var scaled = FrameBitmapBridge.FromBitmapSource(bmp).Resize(tw, th);
            bmp = FrameBitmapBridge.ToBitmapSource(scaled);
        }
        bool copied = _settings.AutoCopyToClipboard && FrameBitmapBridge.TryCopyToClipboard(bmp, out _);
        _ = SaveCaptureAsync(bmp, "Full", alsoCopied: copied);
    }

    private CaptureFrame ApplyResolutionTarget(CaptureFrame frame, Win32Native.RECT sourceRect, bool isFullScreen)
    {
        var mon = DisplayTopology.GetMonitorInfoForPoint(sourceRect.Left + sourceRect.Width / 2, sourceRect.Top + sourceRect.Height / 2);
        var (tw, th) = QualityProfiles.ResolveScreenshotSize(frame.Width, frame.Height, mon.MonitorRect.Width, mon.MonitorRect.Height, _settings.ActiveResolutionProfile, isFullScreen);
        return (tw == frame.Width && th == frame.Height) ? frame : frame.Resize(tw, th);
    }

    private BitmapSource ApplyResolutionTarget(BitmapSource bmp, Win32Native.RECT sourceRect, bool isFullScreen)
    {
        var mon = DisplayTopology.GetMonitorInfoForPoint(sourceRect.Left + sourceRect.Width / 2, sourceRect.Top + sourceRect.Height / 2);
        var (tw, th) = QualityProfiles.ResolveScreenshotSize(bmp.PixelWidth, bmp.PixelHeight, mon.MonitorRect.Width, mon.MonitorRect.Height, _settings.ActiveResolutionProfile, isFullScreen);
        if (tw == bmp.PixelWidth && th == bmp.PixelHeight) return bmp;
        var frame = FrameBitmapBridge.FromBitmapSource(bmp).Resize(tw, th);
        return FrameBitmapBridge.ToBitmapSource(frame);
    }

    private void RestoreLastCapture()
    {
        if (CaptureRecoveryStore.TryLoadLast() is not { } rec)
        {
            _toasts.Show("Nothing to restore", "No recent recovery snapshot found.", ToastKind.Info);
            return;
        }
        OpenStudioEditor(rec.Frame, null);
        _toasts.Show("Capture restored", $"{rec.Frame.Width}×{rec.Frame.Height} px opened in Studio.", ToastKind.Info);
    }

    public async void OpenRuler()
    {
        if (_captureInProgress) return;
        await PrepareDesktopSnapshotAsync((frame, bounds, _) =>
        {
            var ruler = new RulerWindow(frame, bounds, _settings);
            ruler.ShowDialog();
        });
    }

    public async void OpenColorPicker()
    {
        if (_captureInProgress) return;
        await PrepareDesktopSnapshotAsync((frame, bounds, _) =>
        {
            var picker = new ColorPickerWindow(
                frame,
                bounds,
                _settings.RecentColors,
                hex =>
                {
                    _settings.RememberColor(hex);
                    _settings.Save();
                },
                _settings.ColorPickerCopyFormat,
                removeHex =>
                {
                    _settings.RemoveRecentColor(removeHex);
                    _settings.Save();
                },
                () =>
                {
                    _settings.ClearRecentColors();
                    _settings.Save();
                },
                fmt =>
                {
                    _settings.ColorPickerCopyFormat = fmt;
                    _settings.Save();
                });
            if (picker.ShowDialog() == true && !string.IsNullOrEmpty(picker.PickedFormattedColor))
            {
                _toasts.Show("Colour copied", picker.PickedFormattedColor, swatchHex: picker.PickedHex);
                _hub?.SetStatus($"Picked & copied {picker.PickedFormattedColor}");
            }
        });
    }

    private void StartRecording(Win32Native.RECT rect, RecordingFormat format)
    {
        string ext = format == RecordingFormat.Gif ? "gif" : "mp4";
        string prefix = format == RecordingFormat.Gif ? "Clip" : "Video";
        string outPath = _settings.NextOutputPath(prefix, ext);
        var mp4Profile = _settings.ActiveMp4Profile;
        var gifProfile = _settings.ActiveGifProfile;
        int fps = format == RecordingFormat.Gif ? gifProfile.Fps : mp4Profile.Fps;
        string qLabel = format == RecordingFormat.Gif ? gifProfile.ShortLabel : mp4Profile.ShortLabel;

        var recorder = new ScreenRecorder(
            rect.Left, rect.Top, rect.Width, rect.Height,
            outPath,
            format,
            fps,
            _settings.IncludeCursorInRecordings,
            _settings.EnableGifDithering,
            gifProfile.MaxWidth,
            mp4Profile,
            gifProfile,
            mp4BitrateKbpsOverride: null, // Scale bitrate cleanly by actual resolution × FPS!
            _settings.ActiveCaptureProfile.ForceGdi);

        var hud = new RecordingHudWindow(
            recorder,
            rect,
            _settings,
            savedPath =>
            {
                AddRecentEntry(savedPath, ext.ToUpperInvariant(), null);
                _toasts.Show(
                    $"{ext.ToUpperInvariant()} ({qLabel}) saved",
                    Path.GetFileName(savedPath),
                    ToastKind.Success,
                    actionLabel: "Show",
                    onAction: () =>
                    {
                        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{savedPath}\"") { UseShellExecute = true }); }
                        catch { }
                    },
                    durationMs: 4200);
                _hub?.SetStatus($"Saved {ext.ToUpperInvariant()} ({qLabel}): {Path.GetFileName(savedPath)}");
            },
            () =>
            {
                _toasts.Show("Recording discarded", "", ToastKind.Info, durationMs: 2000);
                _hub?.SetStatus("Recording discarded.");
            });

        hud.Show();
    }

    private async Task RunOcrAndShowAsync(CaptureFrame frame)
    {
        try
        {
            var ocrProfile = _settings.ActiveOcrProfile;
            _hub?.SetStatus($"Running offline OCR ({ocrProfile.ShortLabel})...");
            var result = await OcrService.RecognizeAsync(frame, _settings.PreferredOcrLanguage, ocrProfile.Mode);
            var win = new OcrResultWindow(frame, result, _settings, f => OpenStudioEditor(f, null));
            win.Show();
            int words = result.Lines.Sum(l => l.Words.Count);
            _hub?.SetStatus($"OCR ({ocrProfile.ShortLabel}) extracted {words} words.");
            _toasts.Show(
                words > 0 ? "OCR complete" : "No text found",
                words > 0 ? $"{words} word(s) extracted ({result.LanguageTag} · {ocrProfile.ShortLabel})." : "Try a tighter crop or another language.",
                words > 0 ? ToastKind.Success : ToastKind.Info);
        }
        catch (Exception ex)
        {
            AppLogger.Error("OCR", "OCR extraction failed", ex);
            ShotSenseDialog.Show(_hub, "OCR failed", $"OCR extraction failed:\n{ex.Message}", ShotSenseDialogTone.Warning);
        }
    }

    private void OpenStudioEditor(CaptureFrame frame, IReadOnlyList<Models.AnnotationItem>? initial)
    {
        var editor = new AnnotationEditorWindow(
            frame,
            initial,
            _settings,
            ext => _settings.NextOutputPath("Shot", ext),
            PinBitmap,
            savedPath =>
            {
                var thumb = MakeThumbnailFromPath(savedPath);
                string kind = Path.GetExtension(savedPath).TrimStart('.').ToUpperInvariant();
                AddRecentEntry(savedPath, kind == "JPEG" ? "JPG" : kind, thumb);
            },
            OpenExternalFile);
        editor.Show();
        editor.Activate();
    }

    private void PinBitmap(BitmapSource bitmap, string title)
    {
        var pin = new PinnedWindow(
            bitmap,
            title,
            _settings,
            ext => _settings.NextOutputPath("Pin", ext),
            bmp => OpenStudioEditor(FrameBitmapBridge.FromBitmapSource(bmp), null),
            bmp => _ = RunOcrAndShowAsync(FrameBitmapBridge.FromBitmapSource(bmp)),
            CloseAllPins);

        pin.Closed += (_, _) => _pins.Remove(pin);
        _pins.Add(pin);
        pin.Show();
    }

    private void CloseAllPins()
    {
        int count = _pins.Count;
        foreach (var pin in _pins.ToList())
            pin.Close();
        _pins.Clear();
        if (count > 0)
            _toasts.Show("Closed pins", $"Removed {count} pinned capture(s).", ToastKind.Info, durationMs: 2000);
    }

    /// <summary>
    /// Encodes & saves screenshots off the UI thread so Copy / Save stay instant.
    /// </summary>
    private async Task SaveCaptureAsync(BitmapSource bitmap, string prefix, bool alsoCopied = false)
    {
        var profile = _settings.ActiveImageProfile;
        string ext = profile.Extension;
        string path = _settings.NextOutputPath(prefix, ext);
        var thumb = MakeThumbnail(bitmap, _settings.ActiveThumbnailProfile.DecodePixelWidth);
        string kind = ext.ToUpperInvariant() switch
        {
            "JPG" => "JPG",
            "TIF" => "TIF",
            "BMP" => "BMP",
            _ => "PNG"
        };

        try
        {
            await Task.Run(() => FrameBitmapBridge.SaveBitmap(bitmap, path, profile.JpegQuality));
        }
        catch (Exception ex)
        {
            AppLogger.Error("Save", $"Failed saving capture to {path}", ex);
            _toasts.Show("Save failed", ex.Message, ToastKind.Warning, durationMs: 4200);
            _hub?.SetStatus($"Save failed: {ex.Message}");
            return;
        }
        AddRecentEntry(path, kind, thumb);
        string name = Path.GetFileName(path);
        string resLabel = _settings.ActiveResolutionProfile.ShortLabel;
        _hub?.SetStatus($"Saved {name} ({bitmap.PixelWidth}×{bitmap.PixelHeight} · {resLabel} · {profile.ShortLabel})");
        _toasts.Show(
            alsoCopied ? "Copied & saved" : "Screenshot saved",
            $"{name} · {bitmap.PixelWidth}×{bitmap.PixelHeight} px · {resLabel} · {profile.ShortLabel}",
            ToastKind.Success,
            actionLabel: "Show",
            onAction: () =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
                catch { }
            },
            durationMs: 3200);
    }

    private void LoadExistingRecentFiles()
    {
        try
        {
            if (!Directory.Exists(_settings.SaveFolder)) return;
            int thumbWidth = _settings.ActiveThumbnailProfile.DecodePixelWidth;
            var files = new DirectoryInfo(_settings.SaveFolder)
                .EnumerateFiles()
                .Where(f => f.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".tif" or ".tiff" or ".bmp" or ".webp" or ".ico" or ".mp4" or ".gif")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(12);

            foreach (var f in files)
            {
                string rawExt = f.Extension.TrimStart('.').ToUpperInvariant();
                string kind = rawExt switch
                {
                    "JPEG" => "JPG",
                    "TIFF" => "TIF",
                    _ => rawExt
                };
                BitmapSource? thumb = kind is "PNG" or "JPG" or "TIF" or "BMP" or "WEBP" or "ICO" ? MakeThumbnailFromPath(f.FullName, thumbWidth) : null;
                _recent.Add(new RecentCaptureEntry(f.FullName, kind, f.LastWriteTime, thumb));
            }
            _hub?.RefreshRecentStrip(_recent);
        }
        catch { }
    }

    private void AddRecentEntry(string path, string kind, BitmapSource? thumb)
    {
        _recent.RemoveAll(r => string.Equals(r.FilePath, path, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, new RecentCaptureEntry(path, kind, DateTime.Now, thumb));
        if (_recent.Count > 15)
            _recent.RemoveRange(15, _recent.Count - 15);
        _hub?.RefreshRecentStrip(_recent);
    }

    private void OpenRecentFile(string path)
    {
        if (!File.Exists(path)) return;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (SupportedImageExtensions.Contains(ext))
        {
            var bmp = LoadBitmapUnlocked(path);
            if (bmp is not null)
                OpenStudioEditor(FrameBitmapBridge.FromBitmapSource(bmp), null);
        }
        else
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    private void PinRecentFile(string path)
    {
        var bmp = LoadBitmapUnlocked(path);
        if (bmp is not null)
        {
            PinBitmap(bmp, Path.GetFileName(path));
            _toasts.Show("Pinned capture", Path.GetFileName(path), ToastKind.Success, durationMs: 2200);
        }
    }

    private void RenameRecentEntry(string oldPath, string newPath)
    {
        int idx = _recent.FindIndex(r => string.Equals(r.FilePath, oldPath, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            var cur = _recent[idx];
            _recent[idx] = cur with { FilePath = newPath };
            _hub?.RefreshRecentStrip(_recent);
        }
        int extIdx = _settings.OpenedExternalFiles.FindIndex(p => string.Equals(p, oldPath, StringComparison.OrdinalIgnoreCase));
        if (extIdx >= 0)
        {
            _settings.OpenedExternalFiles[extIdx] = newPath;
            _settings.Save();
        }
    }

    private void CopyRecentFile(string path)
    {
        var bmp = LoadBitmapUnlocked(path);
        if (bmp is not null)
        {
            if (FrameBitmapBridge.TryCopyToClipboard(bmp, out string? err))
            {
                _hub?.SetStatus($"Copied {Path.GetFileName(path)} to clipboard.");
                _toasts.Show("Copied to clipboard", Path.GetFileName(path), ToastKind.Success, durationMs: 2200);
            }
            else
            {
                _toasts.Show("Clipboard busy", err ?? "Could not copy image.", ToastKind.Warning, durationMs: 3000);
            }
        }
    }

    private void DeleteRecentFile(string path)
    {
        // Permanently purge any previously pending staged delete before replacing it
        FinalizePendingDeletedFile();

        var entry = _recent.FirstOrDefault(r => string.Equals(r.FilePath, path, StringComparison.OrdinalIgnoreCase))
            ?? new RecentCaptureEntry(path, Path.GetExtension(path).TrimStart('.').ToUpperInvariant(), DateTime.Now, null);

        string stagedPath = path;
        if (File.Exists(path))
        {
            try
            {
                string trashDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ShotSense",
                    "Trash");
                Directory.CreateDirectory(trashDir);
                stagedPath = Path.Combine(trashDir, $"{Guid.NewGuid():N}_{Path.GetFileName(path)}");
                try
                {
                    File.Move(path, stagedPath, overwrite: true);
                }
                catch
                {
                    // Cross-volume fallback: stage beside original file
                    stagedPath = Path.Combine(Path.GetDirectoryName(path)!, $".shotsense-del-{Guid.NewGuid():N}");
                    File.Move(path, stagedPath, overwrite: true);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Delete", $"Failed staging delete for {path}: {ex.Message}");
                _toasts.Show("Could not delete file", ex.Message, ToastKind.Warning, durationMs: 3600);
                return;
            }
        }

        _pendingDelete = new PendingDeletedFile(path, stagedPath, entry);
        _recent.RemoveAll(r => string.Equals(r.FilePath, path, StringComparison.OrdinalIgnoreCase));
        _hub?.RefreshRecentStrip(_recent);

        string fileName = Path.GetFileName(path);
        _hub?.ShowDeleteUndoBanner(fileName);
        _toasts.Show(
            $"Deleted {fileName}",
            "Restore available for 5s.",
            ToastKind.Warning,
            actionLabel: "Restore",
            onAction: () =>
            {
                _hub?.HideDeleteUndoBanner();
                RestorePendingDeletedFile();
            },
            durationMs: 5000);
    }

    private void RestorePendingDeletedFile()
    {
        var pending = _pendingDelete;
        if (pending is null) return;
        _pendingDelete = null;

        try
        {
            if (File.Exists(pending.StagedPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pending.OriginalPath)!);
                File.Move(pending.StagedPath, pending.OriginalPath, overwrite: true);
            }
            _recent.RemoveAll(r => string.Equals(r.FilePath, pending.OriginalPath, StringComparison.OrdinalIgnoreCase));
            _recent.Insert(0, pending.Entry);
            _hub?.RefreshRecentStrip(_recent);
            _hub?.SetStatus($"Restored {Path.GetFileName(pending.OriginalPath)}");
            _toasts.Show("File restored", Path.GetFileName(pending.OriginalPath), ToastKind.Success, durationMs: 2400);
        }
        catch (Exception ex)
        {
            _toasts.Show("Could not restore file", ex.Message, ToastKind.Warning, durationMs: 3600);
        }
    }

    private void FinalizePendingDeletedFile()
    {
        var pending = _pendingDelete;
        if (pending is null) return;
        _pendingDelete = null;
        try
        {
            if (File.Exists(pending.StagedPath))
                File.Delete(pending.StagedPath);
        }
        catch { }
    }

    private static BitmapSource? LoadBitmapUnlocked(string path) =>
        FrameBitmapBridge.LoadImagePreservingFidelity(path);

    private static BitmapSource? MakeThumbnailFromPath(string path, int decodeWidth = 360)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.DecodePixelWidth = Math.Clamp(decodeWidth, 120, 640);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    private static BitmapSource MakeThumbnail(BitmapSource source, int targetWidth = 360)
    {
        double scale = Math.Min(1.0, Math.Clamp(targetWidth, 120, 640) / (double)Math.Max(1, source.PixelWidth));
        if (scale >= 0.98) return source;
        var tb = new TransformedBitmap(source, new System.Windows.Media.ScaleTransform(scale, scale));
        tb.Freeze();
        return tb;
    }

    public void Dispose()
    {
        SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        if (_hotkeyHost is not null)
        {
            nint hwnd = _hotkeyHost.Handle;
            foreach (var (id, _) in HotkeyBindings)
                Win32Native.UnregisterHotKey(hwnd, id);
            _hotkeyHost.RemoveHook(HotkeyWndProc);
            _hotkeyHost.Dispose();
        }
        CloseAllPins();
        _quickMenu?.Close();
        _bubble?.Close();
        FinalizePendingDeletedFile();
        _toasts.Dispose();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _backendProbe?.Dispose();
    }
}
