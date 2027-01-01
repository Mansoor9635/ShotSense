using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Media;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public partial class RecordingHudWindow : Window
{
    private readonly ScreenRecorder _recorder;
    private readonly Win32Native.RECT _region;
    private readonly AppSettings _settings;
    private readonly Action<string> _onFinished;
    private readonly Action _onCancelled;
    private readonly DispatcherTimer _pulseTimer;
    private readonly DispatcherTimer _countdownTimer;
    private readonly Window _borderWindow;

    private int _countdownRemaining;
    private bool _pulseOn = true;
    private bool _stopping;
    private bool _recordingStarted;
    private bool _compactMode;

    public RecordingHudWindow(
        ScreenRecorder recorder,
        Win32Native.RECT region,
        AppSettings settings,
        Action<string> onFinished,
        Action onCancelled)
    {
        InitializeComponent();
        _recorder = recorder;
        _region = region;
        _settings = settings;
        _onFinished = onFinished;
        _onCancelled = onCancelled;
        _countdownRemaining = Math.Clamp(settings.RecordingCountdownSeconds, 0, 5);

        FormatBadge.Text = recorder.Format == RecordingFormat.Gif
            ? $"REC · GIF ({recorder.QualityLabel})"
            : $"REC · MP4 ({recorder.QualityLabel})";
        _borderWindow = BuildRegionBorderWindow(region, settings);

        _recorder.StatusUpdated += OnRecorderStatusUpdated;

        _pulseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
        _pulseTimer.Tick += (_, _) =>
        {
            if (MotionPolicy.ShouldReduceMotion)
            {
                RecDot.Opacity = _recorder.IsPaused ? 0.45 : 1.0;
                return;
            }
            _pulseOn = !_pulseOn;
            RecDot.Opacity = _recorder.IsPaused ? 0.35 : (_pulseOn ? 1.0 : 0.35);
        };

        _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _countdownTimer.Tick += (_, _) =>
        {
            _countdownRemaining--;
            if (_countdownRemaining <= 0)
            {
                _countdownTimer.Stop();
                BeginActualRecording();
            }
            else
            {
                CountdownNumber.Text = _countdownRemaining.ToString();
                SpringAnimator.Shared.SpringPopIn(CountdownNumber, 1.35, 0, 0, SpringConfig.Bouncy);
            }
        };

        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.TransientAcrylic, _settings, excludeFromCapture: true);
            PositionNearRegion();
            _borderWindow.Show();

            if (_countdownRemaining > 0)
            {
                CountdownNumber.Text = _countdownRemaining.ToString();
                CountdownPill.Visibility = Visibility.Visible;
                SpringAnimator.Shared.SpringPopIn(CountdownPill, 0.85, 10, 0, SpringConfig.FloatingToolbar);
                _countdownTimer.Start();
            }
            else
            {
                BeginActualRecording();
            }
        };

        Closed += (_, _) =>
        {
            _recorder.StatusUpdated -= OnRecorderStatusUpdated;
            _countdownTimer.Stop();
            _pulseTimer.Stop();
            _borderWindow.Close();
        };
    }

    private void OnRecorderStatusUpdated(RecordingStatus status)
    {
        Dispatcher.BeginInvoke(() =>
        {
            TimerText.Text = $"{(int)status.Elapsed.TotalMinutes:00}:{status.Elapsed.Seconds:00}";
            string tag = status.Backend.Contains("DXGI") ? "DXGI" : "GDI";
            StatsText.Text = $"{status.CurrentFps:0} fps · {tag}";
            RecDot.Opacity = status.IsPaused ? 0.45 : (MotionPolicy.ShouldReduceMotion || _pulseOn ? 1.0 : 0.35);
        });
    }

    private void PositionNearRegion()
    {
        var mon = DisplayTopology.GetMonitorInfoForRect(_region);
        var src = PresentationSource.FromVisual(this);
        double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? mon.DpiScaleX;
        double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? mon.DpiScaleY;

        double barW = Math.Max(280, ActualWidth);
        double barH = Math.Max(48, ActualHeight);
        int desiredX = _region.Left;
        int desiredY = (int)(_region.Bottom + 8 * dpiY);
        if (desiredY + barH * dpiY > mon.WorkRect.Bottom)
            desiredY = (int)(_region.Top - (barH + 8) * dpiY);

        var (cx, cy) = DisplayTopology.ClampIntoWorkArea(desiredX, desiredY, (int)(barW * dpiX), (int)(barH * dpiY), mon.WorkRect);
        Left = cx / dpiX;
        Top = cy / dpiY;
    }

    private void BeginActualRecording()
    {
        if (_recordingStarted) return;
        _recordingStarted = true;
        CountdownPill.Visibility = Visibility.Collapsed;
        HudPill.Visibility = Visibility.Visible;
        SpringAnimator.Shared.SpringPopIn(HudPill, 0.84, 12, 0, SpringConfig.FloatingToolbar);
        _pulseTimer.Start();
        _recorder.Start();
    }

    private void OnSkipCountdownClick(object sender, RoutedEventArgs e)
    {
        _countdownTimer.Stop();
        BeginActualRecording();
    }

    private static Window BuildRegionBorderWindow(Win32Native.RECT rect, AppSettings settings)
    {
        var border = new System.Windows.Shapes.Rectangle
        {
            Stroke = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("Brush.Recording"),
            StrokeThickness = 1.5,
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
            WindowBackdropService.SetExcludedFromCapture(win, settings.ExcludeOwnUiFromCapture);
            WindowBackdropService.SetClickThrough(win, true);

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

    private void OnCompactToggleClick(object sender, RoutedEventArgs e)
    {
        _compactMode = !_compactMode;
        FormatBadge.Visibility = _compactMode ? Visibility.Collapsed : Visibility.Visible;
        StatsText.Visibility = _compactMode ? Visibility.Collapsed : Visibility.Visible;
        BtnPause.Visibility = _compactMode ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        _recorder.TogglePause();
        PauseGlyph.Text = (string)FindResource(_recorder.IsPaused ? "Glyph.Play" : "Glyph.Pause");
        FormatBadge.Text = _recorder.IsPaused
            ? "PAUSED"
            : (_recorder.Format == RecordingFormat.Gif ? $"REC · GIF ({_recorder.QualityLabel})" : $"REC · MP4 ({_recorder.QualityLabel})");
        System.Windows.Automation.AutomationProperties.SetName(BtnPause, _recorder.IsPaused ? "Resume recording" : "Pause recording");
    }

    private async void OnStopClick(object sender, RoutedEventArgs e)
    {
        if (_stopping) return;
        _stopping = true;
        FormatBadge.Visibility = Visibility.Visible;
        StatsText.Visibility = Visibility.Visible;
        FormatBadge.Text = _recorder.Format == RecordingFormat.Gif ? "Encoding GIF..." : "Saving MP4...";
        StatsText.Text = "Off-UI";
        BtnPause.IsEnabled = false;
        BtnStop.IsEnabled = false;
        BtnCompact.IsEnabled = false;
        EncodeProgress.Visibility = Visibility.Visible;

        try
        {
            string savedPath = await _recorder.StopAndSaveAsync();
            _recorder.Dispose();
            Close();
            _onFinished(savedPath);
        }
        catch (Exception ex)
        {
            ShotSense.Core.Diagnostics.AppLogger.Error("Recording", "Recording stop/save failed", ex);
            _recorder.Dispose();
            Close();
            ShotSenseDialog.Show(null, "Recording error", ex.Message, ShotSenseDialogTone.Warning);
            _onCancelled();
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _countdownTimer.Stop();
        _recorder.Cancel();
        _recorder.Dispose();
        Close();
        _onCancelled();
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    internal void TestBeginNow() => BeginActualRecording();
    internal void TestTogglePause() => OnPauseClick(this, new RoutedEventArgs());
    internal void TestToggleCompact() => OnCompactToggleClick(this, new RoutedEventArgs());
    internal void TestCancel() => OnCancelClick(this, new RoutedEventArgs());
    internal string TestFormatBadge => FormatBadge.Text;
    internal bool TestStatsVisible => StatsText.Visibility == Visibility.Visible;
}
