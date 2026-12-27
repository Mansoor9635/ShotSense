using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using ShotSense.App.Rendering;
using ShotSense.App.Windows;
using ShotSense.Core.Capture;
using ShotSense.Core.Media;
using ShotSense.Core.Native;
using ShotSense.Core.Ocr;
using ShotSense.Core.Settings;

namespace ShotSense.App.Services;

/// <summary>
/// Central application coordinator managing the System Tray icon, global Win32 hotkeys,
/// DXGI/GDI screen capture orchestration, recent capture gallery, pins, recordings, and tools.
/// </summary>
public sealed class AppController : IDisposable
{
    private const int HotkeyRegion = 9001;
    private const int HotkeyWindow = 9002;
    private const int HotkeyOcr = 9003;
    private const int HotkeyRecord = 9004;
    private const int HotkeyPicker = 9005;
    private const int HotkeyRuler = 9006;
    private const int HotkeyScroll = 9007;

    private readonly AppSettings _settings;
    private readonly List<PinnedWindow> _pins = [];
    private readonly List<RecentCaptureEntry> _recent = [];
    private DxgiScreenCapturer? _backendProbe;
    private MainHubWindow? _hub;
    private NotifyIcon? _trayIcon;
    private HwndSource? _hotkeyHost;
    private bool _captureInProgress;

    public AppController()
    {
        _settings = AppSettings.Load();
    }

    public void Initialize(bool startMinimized)
    {
        try
        {
            _backendProbe = new DxgiScreenCapturer();
        }
        catch
        {
            _backendProbe = null;
        }

        _hub = new MainHubWindow(
            _settings,
            () => _backendProbe?.ActiveBackend ?? "Win32 GDI BitBlt",
            StartOverlayCapture,
            CaptureFullScreen,
            OpenRuler,
            OpenColorPicker,
            OpenRecentFile,
            PinRecentFile,
            CopyRecentFile,
            DeleteRecentFile,
            () => _settings.Save());

        InitTrayIcon();
        RegisterGlobalHotkeys();
        LoadExistingRecentFiles();

        if (!startMinimized)
        {
            _hub.Show();
        }
        else
        {
            ShowBalloon("ShotSense is ready", "Press Ctrl+Shift+S to capture, or click the tray icon.");
        }
    }

    private void InitTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open ShotSense Hub", null, (_, _) => ShowHub());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Region Capture   (Ctrl+Shift+S)", null, (_, _) => StartOverlayCapture(CaptureMode.Region));
        menu.Items.Add("Window Capture   (Ctrl+Shift+W)", null, (_, _) => StartOverlayCapture(CaptureMode.Window));
        menu.Items.Add("Full Screen", null, (_, _) => CaptureFullScreen());
        menu.Items.Add("Scroll Capture   (Ctrl+Shift+L)", null, (_, _) => StartOverlayCapture(CaptureMode.ScrollRegion));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Record MP4       (Ctrl+Shift+R)", null, (_, _) => StartOverlayCapture(CaptureMode.RecordMp4));
        menu.Items.Add("Record GIF", null, (_, _) => StartOverlayCapture(CaptureMode.RecordGif));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("OCR Text Snip    (Ctrl+Shift+O)", null, (_, _) => StartOverlayCapture(CaptureMode.Ocr));
        menu.Items.Add("Pixel Ruler      (Ctrl+Shift+M)", null, (_, _) => OpenRuler());
        menu.Items.Add("Color Picker     (Ctrl+Shift+C)", null, (_, _) => OpenColorPicker());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Close All Pins", null, (_, _) => CloseAllPins());
        menu.Items.Add("Open Captures Folder", null, (_, _) =>
        {
            Directory.CreateDirectory(_settings.SaveFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", _settings.SaveFolder) { UseShellExecute = true });
        });
        menu.Items.Add("Exit ShotSense", null, (_, _) => System.Windows.Application.Current.Shutdown());

        _trayIcon = new NotifyIcon
        {
            Icon = FrameBitmapBridge.LoadAppIcon(),
            Text = "ShotSense — Screenshot & Screen Toolkit",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => ShowHub();
    }

    private void RegisterGlobalHotkeys()
    {
        var parameters = new HwndSourceParameters("ShotSenseHotkeyHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hotkeyHost = new HwndSource(parameters);
        _hotkeyHost.AddHook(HotkeyWndProc);

        nint hwnd = _hotkeyHost.Handle;
        uint mods = Win32Native.MOD_CONTROL | Win32Native.MOD_SHIFT | Win32Native.MOD_NOREPEAT;

        Win32Native.RegisterHotKey(hwnd, HotkeyRegion, mods, (uint)Keys.S);
        Win32Native.RegisterHotKey(hwnd, HotkeyWindow, mods, (uint)Keys.W);
        Win32Native.RegisterHotKey(hwnd, HotkeyOcr, mods, (uint)Keys.O);
        Win32Native.RegisterHotKey(hwnd, HotkeyRecord, mods, (uint)Keys.R);
        Win32Native.RegisterHotKey(hwnd, HotkeyPicker, mods, (uint)Keys.C);
        Win32Native.RegisterHotKey(hwnd, HotkeyRuler, mods, (uint)Keys.M);
        Win32Native.RegisterHotKey(hwnd, HotkeyScroll, mods, (uint)Keys.L);
    }

    private nint HotkeyWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == Win32Native.WM_HOTKEY)
        {
            handled = true;
            switch (wParam.ToInt32())
            {
                case HotkeyRegion: StartOverlayCapture(CaptureMode.Region); break;
                case HotkeyWindow: StartOverlayCapture(CaptureMode.Window); break;
                case HotkeyOcr: StartOverlayCapture(CaptureMode.Ocr); break;
                case HotkeyRecord: StartOverlayCapture(CaptureMode.RecordMp4); break;
                case HotkeyPicker: OpenColorPicker(); break;
                case HotkeyRuler: OpenRuler(); break;
                case HotkeyScroll: StartOverlayCapture(CaptureMode.ScrollRegion); break;
            }
        }
        return 0;
    }

    private void ShowHub()
    {
        if (_hub is null) return;
        _hub.Show();
        if (_hub.WindowState == WindowState.Minimized)
            _hub.WindowState = WindowState.Normal;
        _hub.Activate();
    }

    private async Task PrepareDesktopSnapshotAsync(Action<CaptureFrame, Win32Native.RECT, IReadOnlyList<WindowTarget>> onReady)
    {
        if (_captureInProgress) return;
        _captureInProgress = true;

        bool hubWasVisible = _hub?.IsVisible == true;
        if (hubWasVisible) _hub!.Hide();

        try
        {
            int delayMs = Math.Max(140, _settings.CaptureDelaySeconds * 1000);
            await Task.Delay(delayMs);

            var virtualBounds = Win32Native.GetVirtualScreenBounds();
            var windows = WindowEnumerator.EnumerateVisibleWindows(_hub is null ? null : new WindowInteropHelper(_hub).Handle);
            // Prefer raw GPU-native DXGI Desktop Duplication for maximum lossless quality (falls back seamlessly to GDI for multi-monitor/RDP)
            var frame = _backendProbe is not null
                ? _backendProbe.CaptureRegion(virtualBounds.Left, virtualBounds.Top, virtualBounds.Width, virtualBounds.Height, includeCursor: false, timeoutMs: 120)
                : GdiScreenCapturer.CaptureRegion(virtualBounds.Left, virtualBounds.Top, virtualBounds.Width, virtualBounds.Height);
            onReady(frame, virtualBounds, windows);
        }
        finally
        {
            _captureInProgress = false;
            if (hubWasVisible && _hub is not null)
            {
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
            var overlay = new CaptureOverlayWindow(
                frame,
                bounds,
                windows,
                mode,
                _settings.ShowFloatingToolbar,
                _settings.DefaultAnnotationColor);

            if (overlay.ShowDialog() != true || overlay.Result is null)
                return;

            var res = overlay.Result;
            switch (mode)
            {
                case CaptureMode.Ocr:
                    _ = RunOcrAndShowAsync(res.Frame);
                    return;

                case CaptureMode.ScrollRegion:
                    var scrollHud = new ScrollCaptureHudWindow(res.ScreenRect, res.Frame, stitched =>
                    {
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

            // Handle post-capture action chosen on the Spring-Animated Floating Toolbar
            switch (res.Action)
            {
                case "Copy":
                    FrameBitmapBridge.CopyToClipboard(res.FlattenedBitmap);
                    string autoPath = SaveCaptureAndRecord(res.FlattenedBitmap, "Shot");
                    ShowBalloon("Copied to clipboard", $"Saved {Path.GetFileName(autoPath)}");
                    _hub?.SetStatus($"Copied & saved {Path.GetFileName(autoPath)}");
                    break;

                case "Save":
                    string savedPath = SaveCaptureAndRecord(res.FlattenedBitmap, "Shot");
                    if (_settings.AutoCopyToClipboard)
                        FrameBitmapBridge.CopyToClipboard(res.FlattenedBitmap);
                    ShowBalloon("Screenshot saved", Path.GetFileName(savedPath));
                    _hub?.SetStatus($"Saved {Path.GetFileName(savedPath)}");
                    break;

                case "Pin":
                    PinBitmap(res.FlattenedBitmap, $"Pin {res.Frame.Width}×{res.Frame.Height}");
                    if (_settings.AutoCopyToClipboard)
                        FrameBitmapBridge.CopyToClipboard(res.FlattenedBitmap);
                    break;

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
        await PrepareDesktopSnapshotAsync((frame, _, _) =>
        {
            var bmp = FrameBitmapBridge.ToBitmapSource(frame);
            if (_settings.AutoCopyToClipboard)
                FrameBitmapBridge.CopyToClipboard(bmp);
            string path = SaveCaptureAndRecord(bmp, "Full");
            ShowBalloon("Full screen captured", $"Saved & copied {Path.GetFileName(path)}");
            _hub?.SetStatus($"Captured full screen ({frame.Width}×{frame.Height}) → {Path.GetFileName(path)}");
        });
    }

    public async void OpenRuler()
    {
        if (_captureInProgress) return;
        await PrepareDesktopSnapshotAsync((frame, bounds, _) =>
        {
            var ruler = new RulerWindow(frame, bounds);
            ruler.ShowDialog();
        });
    }

    public async void OpenColorPicker()
    {
        if (_captureInProgress) return;
        await PrepareDesktopSnapshotAsync((frame, bounds, _) =>
        {
            var picker = new ColorPickerWindow(frame, bounds, _settings.RecentColors, hex =>
            {
                _settings.RememberColor(hex);
                _settings.Save();
            });
            if (picker.ShowDialog() == true && !string.IsNullOrEmpty(picker.PickedFormattedColor))
            {
                ShowBalloon("Color copied", picker.PickedFormattedColor);
                _hub?.SetStatus($"Picked & copied {picker.PickedFormattedColor}");
            }
        });
    }

    private void StartRecording(Win32Native.RECT rect, RecordingFormat format)
    {
        string ext = format == RecordingFormat.Gif ? "gif" : "mp4";
        string prefix = format == RecordingFormat.Gif ? "Clip" : "Video";
        string outPath = _settings.NextOutputPath(prefix, ext);
        int fps = format == RecordingFormat.Gif ? _settings.GifFps : _settings.Mp4Fps;

        var recorder = new ScreenRecorder(
            rect.Left, rect.Top, rect.Width, rect.Height,
            outPath,
            format,
            fps,
            _settings.IncludeCursorInRecordings,
            _settings.EnableGifDithering,
            _settings.GifMaxWidth);

        var hud = new RecordingHudWindow(
            recorder,
            rect,
            savedPath =>
            {
                AddRecentEntry(savedPath, ext.ToUpperInvariant(), null);
                ShowBalloon($"{ext.ToUpperInvariant()} recording saved", Path.GetFileName(savedPath));
                _hub?.SetStatus($"Saved recording: {Path.GetFileName(savedPath)}");
                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{savedPath}\"") { UseShellExecute = true });
                }
                catch { }
            },
            () => _hub?.SetStatus("Recording discarded."));

        hud.Show();
    }

    private async Task RunOcrAndShowAsync(CaptureFrame frame)
    {
        try
        {
            _hub?.SetStatus("Running offline OCR...");
            var result = await OcrService.RecognizeAsync(frame, _settings.PreferredOcrLanguage);
            var win = new OcrResultWindow(frame, result, f => OpenStudioEditor(f, null));
            win.Show();
            _hub?.SetStatus($"OCR extracted {result.Lines.Sum(l => l.Words.Count)} words.");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"OCR extraction failed:\n{ex.Message}", "ShotSense", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenStudioEditor(CaptureFrame frame, IReadOnlyList<Models.AnnotationItem>? initial)
    {
        var editor = new AnnotationEditorWindow(
            frame,
            initial,
            _settings.PreferredOcrLanguage,
            ext => _settings.NextOutputPath("Shot", ext),
            PinBitmap,
            savedPath =>
            {
                var thumb = MakeThumbnailFromPath(savedPath);
                AddRecentEntry(savedPath, "PNG", thumb);
            });
        editor.Show();
        editor.Activate();
    }

    private void PinBitmap(BitmapSource bitmap, string title)
    {
        var pin = new PinnedWindow(
            bitmap,
            title,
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
        foreach (var pin in _pins.ToList())
            pin.Close();
        _pins.Clear();
    }

    private string SaveCaptureAndRecord(BitmapSource bitmap, string prefix)
    {
        string path = _settings.NextOutputPath(prefix, "png");
        FrameBitmapBridge.SavePng(bitmap, path);
        var thumb = MakeThumbnail(bitmap);
        AddRecentEntry(path, "PNG", thumb);
        return path;
    }

    private void LoadExistingRecentFiles()
    {
        try
        {
            if (!Directory.Exists(_settings.SaveFolder)) return;
            var files = new DirectoryInfo(_settings.SaveFolder)
                .EnumerateFiles()
                .Where(f => f.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".mp4" or ".gif")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(12);

            foreach (var f in files)
            {
                string kind = f.Extension.TrimStart('.').ToUpperInvariant();
                BitmapSource? thumb = kind is "PNG" or "JPG" or "JPEG" ? MakeThumbnailFromPath(f.FullName) : null;
                _recent.Add(new RecentCaptureEntry(f.FullName, kind == "JPEG" ? "JPG" : kind, f.LastWriteTime, thumb));
            }
            _hub?.RefreshRecentStrip(_recent);
        }
        catch
        {
            // Ignore unreadable recent directory
        }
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
        if (ext is ".png" or ".jpg" or ".jpeg")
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
            PinBitmap(bmp, Path.GetFileName(path));
    }

    private void CopyRecentFile(string path)
    {
        var bmp = LoadBitmapUnlocked(path);
        if (bmp is not null)
        {
            FrameBitmapBridge.CopyToClipboard(bmp);
            _hub?.SetStatus($"Copied {Path.GetFileName(path)} to clipboard.");
        }
    }

    private void DeleteRecentFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
        _recent.RemoveAll(r => string.Equals(r.FilePath, path, StringComparison.OrdinalIgnoreCase));
        _hub?.RefreshRecentStrip(_recent);
    }

    private static BitmapSource? LoadBitmapUnlocked(string path)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? MakeThumbnailFromPath(string path)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.DecodePixelWidth = 220;
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource MakeThumbnail(BitmapSource source)
    {
        double scale = Math.Min(1.0, 220.0 / Math.Max(1, source.PixelWidth));
        if (scale >= 0.98) return source;
        var tb = new TransformedBitmap(source, new System.Windows.Media.ScaleTransform(scale, scale));
        tb.Freeze();
        return tb;
    }

    private void ShowBalloon(string title, string text)
    {
        _trayIcon?.ShowBalloonTip(2000, title, text, ToolTipIcon.None);
    }

    public void Dispose()
    {
        if (_hotkeyHost is not null)
        {
            nint hwnd = _hotkeyHost.Handle;
            for (int id = HotkeyRegion; id <= HotkeyScroll; id++)
                Win32Native.UnregisterHotKey(hwnd, id);
            _hotkeyHost.RemoveHook(HotkeyWndProc);
            _hotkeyHost.Dispose();
        }
        CloseAllPins();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _backendProbe?.Dispose();
    }
}
