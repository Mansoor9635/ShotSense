using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.Core.Capture;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;

namespace ShotSense.App.Windows;

public partial class ScrollCaptureHudWindow : Window
{
    private readonly Win32Native.RECT _region;
    private readonly ScrollStitcher _stitcher;
    private readonly Action<CaptureFrame> _onFinished;
    private readonly DispatcherTimer _sampleTimer;
    private readonly DispatcherTimer _autoScrollTimer;
    private readonly Window _borderWindow;
    private bool _autoScrolling;
    private int _staleTicks;

    public ScrollCaptureHudWindow(Win32Native.RECT region, CaptureFrame initialFrame, Action<CaptureFrame> onFinished)
    {
        InitializeComponent();
        _region = region;
        _stitcher = new ScrollStitcher(initialFrame);
        _onFinished = onFinished;
        _borderWindow = BuildBorderWindow(region);

        UpdatePreview(initialFrame);

        _sampleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _sampleTimer.Tick += (_, _) => CaptureAndStitch();

        _autoScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(340) };
        _autoScrollTimer.Tick += (_, _) =>
        {
            int cx = _region.Left + _region.Width / 2;
            int cy = _region.Top + _region.Height / 2;
            Win32Native.SendMouseWheel(cx, cy, -3);
        };

        Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Native.SetWindowDisplayAffinity(hwnd, Win32Native.WDA_EXCLUDEFROMCAPTURE);

            var src = PresentationSource.FromVisual(this);
            double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            double rightX = _region.Right / dpiX + 12;
            double leftX = _region.Left / dpiX - Width - 12;
            Left = (rightX + Width <= SystemParameters.VirtualScreenWidth) ? rightX : Math.Max(12, leftX);
            Top = Math.Clamp(_region.Top / dpiY, 16, Math.Max(16, SystemParameters.VirtualScreenHeight - Height - 16));

            _borderWindow.Show();
            SpringAnimator.Shared.SpringPopIn(Card, 0.8, 16, 0, SpringConfig.FloatingToolbar);
            _sampleTimer.Start();
        };

        Closed += (_, _) =>
        {
            _sampleTimer.Stop();
            _autoScrollTimer.Stop();
            _borderWindow.Close();
        };
    }

    private static Window BuildBorderWindow(Win32Native.RECT rect)
    {
        var border = new System.Windows.Shapes.Rectangle
        {
            Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2,
            StrokeDashArray = [6, 3]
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

    private void CaptureAndStitch()
    {
        var frame = GdiScreenCapturer.CaptureRegion(_region.Left, _region.Top, _region.Width, _region.Height);
        var res = _stitcher.TryAppend(frame);
        if (res.Appended)
        {
            _staleTicks = 0;
            var merged = _stitcher.BuildResult();
            UpdatePreview(merged);
            InfoText.Text = $"Stitched +{res.DetectedOffsetY} px ({res.Confidence * 100:0}% match)";
        }
        else if (_autoScrolling)
        {
            _staleTicks++;
            if (_staleTicks >= 9)
            {
                StopAutoScroll();
                InfoText.Text = "Reached end of scrollable content!";
            }
        }
    }

    private void UpdatePreview(CaptureFrame frame)
    {
        int thumbW = 204;
        int thumbH = Math.Max(1, (int)Math.Round(frame.Height * (thumbW / (double)frame.Width)));
        var thumb = frame.Width > thumbW ? frame.Resize(thumbW, Math.Min(thumbH, 2400)) : frame;
        PreviewImage.Source = FrameBitmapBridge.ToBitmapSource(thumb);
        SizeText.Text = $"Height: {_stitcher.Height} px  •  {_stitcher.FrameCount} frames";
    }

    private void OnAutoScrollClick(object sender, RoutedEventArgs e)
    {
        if (_autoScrolling) StopAutoScroll();
        else
        {
            _autoScrolling = true;
            _staleTicks = 0;
            BtnAutoScroll.Content = "Pause Auto-Scroll";
            InfoText.Text = "Auto-scrolling... click Pause or Finish anytime.";
            _autoScrollTimer.Start();
        }
    }

    private void StopAutoScroll()
    {
        _autoScrolling = false;
        _autoScrollTimer.Stop();
        BtnAutoScroll.Content = "Start Auto-Scroll";
    }

    private void OnFinishClick(object sender, RoutedEventArgs e)
    {
        StopAutoScroll();
        _sampleTimer.Stop();
        var finalFrame = _stitcher.BuildResult();
        Close();
        _onFinished(finalFrame);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
    private void OnDrag(object sender, MouseButtonEventArgs e) => DragMove();
}
