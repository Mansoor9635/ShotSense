using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.Core.Media;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;

namespace ShotSense.App.Windows;

public partial class RecordingHudWindow : Window
{
    private readonly ScreenRecorder _recorder;
    private readonly Win32Native.RECT _region;
    private readonly Action<string> _onFinished;
    private readonly Action _onCancelled;
    private readonly DispatcherTimer _pulseTimer;
    private readonly Window _borderWindow;
    private bool _pulseOn = true;
    private bool _stopping;

    public RecordingHudWindow(
        ScreenRecorder recorder,
        Win32Native.RECT region,
        Action<string> onFinished,
        Action onCancelled)
    {
        InitializeComponent();
        _recorder = recorder;
        _region = region;
        _onFinished = onFinished;
        _onCancelled = onCancelled;

        FormatBadge.Text = recorder.Format == RecordingFormat.Gif ? "GIF" : "MP4";
        _borderWindow = BuildRegionBorderWindow(region);

        _recorder.StatusUpdated += status =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                TimerText.Text = $"{(int)status.Elapsed.TotalMinutes:00}:{status.Elapsed.Seconds:00}";
                string tag = status.Backend.Contains("DXGI") ? "DXGI" : "GDI";
                StatsText.Text = $"{status.FrameCount}f • {status.CurrentFps:0} fps • {tag}";
                RecDot.Opacity = status.IsPaused ? 0.35 : (_pulseOn ? 1.0 : 0.3);
            });
        };

        _pulseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
        _pulseTimer.Tick += (_, _) =>
        {
            _pulseOn = !_pulseOn;
            RecDot.Opacity = _recorder.IsPaused ? 0.35 : (_pulseOn ? 1.0 : 0.35);
        };

        Loaded += (_, _) =>
        {
            // Exclude both the recording HUD pill and dashed region border from captured frames!
            var helper = new WindowInteropHelper(this);
            Win32Native.SetWindowDisplayAffinity(helper.Handle, Win32Native.WDA_EXCLUDEFROMCAPTURE);

            var src = PresentationSource.FromVisual(this);
            double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Left = Math.Clamp((_region.Left / dpiX), 12, Math.Max(12, SystemParameters.VirtualScreenWidth - ActualWidth - 16));
            double below = _region.Bottom / dpiY + 8;
            double above = _region.Top / dpiY - ActualHeight - 8;
            Top = (below + ActualHeight <= SystemParameters.VirtualScreenHeight) ? below : Math.Max(12, above);

            _borderWindow.Show();
            SpringAnimator.Shared.SpringPopIn(HudPill, 0.78, 16, 0, SpringConfig.FloatingToolbar);
            _pulseTimer.Start();
            _recorder.Start();
        };

        Closed += (_, _) =>
        {
            _pulseTimer.Stop();
            _borderWindow.Close();
        };
    }

    private static Window BuildRegionBorderWindow(Win32Native.RECT rect)
    {
        var border = new System.Windows.Shapes.Rectangle
        {
            Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 63, 94)),
            StrokeThickness = 2,
            StrokeDashArray = [5, 3],
            Fill = System.Windows.Media.Brushes.Transparent
        };

        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            IsHitTestVisible = false,
            ResizeMode = ResizeMode.NoResize,
            Content = border
        };

        win.Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            int ex = Win32Native.GetWindowLongW(hwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLongW(hwnd, Win32Native.GWL_EXSTYLE, ex | Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_LAYERED | Win32Native.WS_EX_TOOLWINDOW);
            Win32Native.SetWindowDisplayAffinity(hwnd, Win32Native.WDA_EXCLUDEFROMCAPTURE);

            var src = PresentationSource.FromVisual(win);
            double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            win.Left = (rect.Left - 2) / dpiX;
            win.Top = (rect.Top - 2) / dpiY;
            win.Width = (rect.Width + 4) / dpiX;
            win.Height = (rect.Height + 4) / dpiY;
        };

        return win;
    }

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        _recorder.TogglePause();
        PauseIcon.Data = (Geometry)FindResource(_recorder.IsPaused ? "IconPlay" : "IconPause");
        FormatBadge.Text = _recorder.IsPaused ? "PAUSED" : (_recorder.Format == RecordingFormat.Gif ? "GIF" : "MP4");
    }

    private async void OnStopClick(object sender, RoutedEventArgs e)
    {
        if (_stopping) return;
        _stopping = true;
        FormatBadge.Text = _recorder.Format == RecordingFormat.Gif ? "ENCODING GIF..." : "SAVING MP4...";
        StatsText.Text = "Finalizing";
        BtnPause.IsEnabled = false;

        try
        {
            string savedPath = await _recorder.StopAndSaveAsync();
            _recorder.Dispose();
            Close();
            _onFinished(savedPath);
        }
        catch (Exception ex)
        {
            _recorder.Dispose();
            Close();
            System.Windows.MessageBox.Show($"Recording error: {ex.Message}", "ShotSense", MessageBoxButton.OK, MessageBoxImage.Warning);
            _onCancelled();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _recorder.Cancel();
        _recorder.Dispose();
        Close();
        _onCancelled();
    }

    private void OnDrag(object sender, MouseButtonEventArgs e) => DragMove();
}
