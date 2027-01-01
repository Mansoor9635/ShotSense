using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public partial class ScrollCaptureHudWindow : Window
{
    private readonly Win32Native.RECT _region;
    private readonly AppSettings _settings;
    private readonly ScrollStitcher _stitcher;
    private readonly object _stitchLock = new();
    private readonly Action<CaptureFrame> _onFinished;
    private readonly DispatcherTimer _sampleTimer;
    private readonly DispatcherTimer _autoScrollTimer;
    private readonly Window _borderWindow;

    private bool _autoScrolling;
    private bool _stitchBusy;
    private int _staleTicks;
    private int _failedMatches;

    public ScrollCaptureHudWindow(Win32Native.RECT region, CaptureFrame initialFrame, AppSettings settings, Action<CaptureFrame> onFinished)
    {
        InitializeComponent();
        _region = region;
        _settings = settings;
        var scrollProfile = settings.ActiveScrollProfile;
        _stitcher = new ScrollStitcher(
            initialFrame,
            maxHeight: scrollProfile.MaxHeight,
            maxMatchScore: scrollProfile.MaxMatchScore,
            maxVerifyDiff: scrollProfile.MaxVerifyDiff,
            denseCols: scrollProfile.DenseCols);
        _onFinished = onFinished;
        _borderWindow = BuildBorderWindow(region, settings);

        UpdatePreview(initialFrame);

        _sampleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(scrollProfile.SampleIntervalMs) };
        _sampleTimer.Tick += async (_, _) => await CaptureAndStitchOffUiAsync();

        _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
        _autoScrollTimer.Tick += (_, _) =>
        {
            int cx = _region.Left + _region.Width / 2;
            int cy = _region.Top + _region.Height / 2;
            Win32Native.SendMouseWheel(cx, cy, -3);
        };

        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.TransientAcrylic, _settings, excludeFromCapture: true);

            var mon = DisplayTopology.GetMonitorInfoForRect(_region);
            var src = PresentationSource.FromVisual(this);
            double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? mon.DpiScaleX;
            double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? mon.DpiScaleY;

            int desiredX = (int)(_region.Right + 12 * dpiX);
            if (desiredX + Width * dpiX > mon.WorkRect.Right)
                desiredX = (int)(_region.Left - (Width + 12) * dpiX);
            var (cx, cy) = DisplayTopology.ClampIntoWorkArea(desiredX, _region.Top, (int)(Width * dpiX), (int)(Height * dpiY), mon.WorkRect);
            Left = cx / dpiX;
            Top = cy / dpiY;

            _borderWindow.Show();
            SpringAnimator.Shared.SpringPopIn(Card, 0.86, 12, 0, SpringConfig.FloatingToolbar);
            _sampleTimer.Start();
        };

        Closed += (_, _) =>
        {
            _sampleTimer.Stop();
            _autoScrollTimer.Stop();
            _borderWindow.Close();
        };
        KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape) Close();
        };
    }

    private static Window BuildBorderWindow(Win32Native.RECT rect, AppSettings settings)
    {
        var border = new System.Windows.Shapes.Rectangle
        {
            Stroke = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("Brush.Accent"),
            StrokeThickness = 1.5,
            StrokeDashArray = [5, 3]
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

    /// <summary>
    /// Runs capture + ScrollStitcher correlation + thumbnail downscale completely off the UI thread!
    /// </summary>
    private async Task CaptureAndStitchOffUiAsync()
    {
        if (_stitchBusy) return;
        _stitchBusy = true;

        try
        {
            var outcome = await Task.Run(() =>
            {
                var frame = GdiScreenCapturer.CaptureRegion(_region.Left, _region.Top, _region.Width, _region.Height);
                ScrollStitchResult res;
                CaptureFrame? thumb = null;
                lock (_stitchLock)
                {
                    res = _stitcher.TryAppend(frame);
                    if (res.Appended)
                    {
                        var full = _stitcher.BuildResult();
                        int thumbW = 216;
                        int thumbH = Math.Max(1, (int)Math.Round(full.Height * (thumbW / (double)full.Width)));
                        thumb = full.Width > thumbW ? full.Resize(thumbW, Math.Min(thumbH, 2200)) : full;
                    }
                }
                return (res, thumb);
            });

            if (outcome.res.Appended)
            {
                _staleTicks = 0;
                _failedMatches = 0;
                WarningBanner.Visibility = Visibility.Collapsed;
                if (outcome.thumb is not null)
                    UpdatePreview(outcome.thumb);
                InfoText.Text = $"Stitched +{outcome.res.DetectedOffsetY} px ({outcome.res.Confidence * 100:0}% match)";
                ProgressBar.Value = Math.Min(100, _stitcher.FrameCount * 8);
            }
            else if (outcome.res.Confidence < 0.35)
            {
                _failedMatches++;
                if (_failedMatches >= 3)
                {
                    WarningBanner.Visibility = Visibility.Visible;
                    WarningText.Text = "Overlap didn't match. Scroll slightly slower or back up, then tap Retry.";
                }
            }
            else if (_autoScrolling)
            {
                _staleTicks++;
                if (_staleTicks >= 9)
                {
                    StopAutoScroll();
                    InfoText.Text = "Reached end of scrollable content.";
                    ProgressBar.Value = 100;
                }
            }
        }
        finally
        {
            _stitchBusy = false;
        }
    }

    private void UpdatePreview(CaptureFrame thumb)
    {
        PreviewImage.Source = FrameBitmapBridge.ToBitmapSource(thumb);
        string frameWord = _stitcher.FrameCount == 1 ? "frame" : "frames";
        SizeText.Text = $"{_stitcher.Height} px  ·  {_stitcher.FrameCount} {frameWord}";
        SizeText.ToolTip = $"Profile: {_settings.ActiveScrollProfile.ShortLabel}";
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        _failedMatches = 0;
        WarningBanner.Visibility = Visibility.Collapsed;
        InfoText.Text = "Retrying frame match...";
        await CaptureAndStitchOffUiAsync();
    }

    private void OnAutoScrollClick(object sender, RoutedEventArgs e)
    {
        if (_autoScrolling) StopAutoScroll();
        else
        {
            _autoScrolling = true;
            _staleTicks = 0;
            BtnAutoScroll.Content = "Pause Scroll";
            InfoText.Text = "Auto-scrolling... pause or finish anytime.";
            _autoScrollTimer.Start();
        }
    }

    private void StopAutoScroll()
    {
        _autoScrolling = false;
        _autoScrollTimer.Stop();
        BtnAutoScroll.Content = "Auto-Scroll";
    }

    private void OnFinishClick(object sender, RoutedEventArgs e)
    {
        StopAutoScroll();
        _sampleTimer.Stop();
        CaptureFrame finalFrame;
        lock (_stitchLock)
        {
            finalFrame = _stitcher.BuildResult();
        }
        CaptureRecoveryStore.SaveAsync(finalFrame, $"Scroll {finalFrame.Width}x{finalFrame.Height}");
        Close();
        _onFinished(finalFrame);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    internal string TestSizeText => SizeText.Text;
    internal void TestFinish() => OnFinishClick(this, new RoutedEventArgs());
    internal void TestRetry() => OnRetryClick(this, new RoutedEventArgs());
    internal bool TestWarningVisible => WarningBanner.Visibility == Visibility.Visible;
}
