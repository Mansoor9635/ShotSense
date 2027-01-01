using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public partial class PinnedWindow : Window
{
    private readonly BitmapSource _bitmap;
    private readonly AppSettings _settings;
    private readonly Action<BitmapSource> _onEditRequested;
    private readonly Action<BitmapSource> _onOcrRequested;
    private readonly Action _onCloseAll;
    private readonly Func<string, string> _nextOutputPath;
    private readonly DispatcherTimer _badgeTimer;
    private readonly double _baseWidth;
    private readonly double _baseHeight;

    private double _zoom = 1.0;
    private double _opacityVal = 1.0;
    private bool _resizing;
    private System.Windows.Point _resizeStartScreen;
    private double _resizeStartWidth;
    public bool IsClickThrough { get; private set; }

    public PinnedWindow(
        BitmapSource bitmap,
        string title,
        AppSettings settings,
        Func<string, string> nextOutputPath,
        Action<BitmapSource> onEditRequested,
        Action<BitmapSource> onOcrRequested,
        Action onCloseAll)
    {
        InitializeComponent();

        _bitmap = bitmap;
        _settings = settings;
        _nextOutputPath = nextOutputPath;
        _onEditRequested = onEditRequested;
        _onOcrRequested = onOcrRequested;
        _onCloseAll = onCloseAll;
        Title = title;

        // Size initial pin against the cursor's active monitor work area (mixed-DPI safe)
        Win32Native.GetCursorPos(out var initPt);
        var initMon = DisplayTopology.GetMonitorInfoForPoint(initPt.X, initPt.Y);
        double maxW = (initMon.WorkRect.Width / Math.Max(0.5, initMon.DpiScaleX)) * 0.52;
        double maxH = (initMon.WorkRect.Height / Math.Max(0.5, initMon.DpiScaleY)) * 0.52;
        double fit = Math.Min(1.0, Math.Min(maxW / bitmap.PixelWidth, maxH / bitmap.PixelHeight));
        _baseWidth = Math.Max(80, bitmap.PixelWidth * fit);
        _baseHeight = Math.Max(60, bitmap.PixelHeight * fit);

        PinImage.Source = bitmap;
        PinImage.Width = _baseWidth;
        PinImage.Height = _baseHeight;
        UpdateScalingMode();

        _badgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _badgeTimer.Tick += (_, _) =>
        {
            _badgeTimer.Stop();
            BadgePill.Visibility = Visibility.Collapsed;
        };

        Loaded += (_, _) =>
        {
            WindowBackdropService.SetExcludedFromCapture(this, _settings.ExcludeOwnUiFromCapture);

            // Center on the monitor containing the cursor (mixed-DPI & negative-coordinate safe!)
            Win32Native.GetCursorPos(out var pt);
            var mon = DisplayTopology.GetMonitorInfoForPoint(pt.X, pt.Y);
            var src = PresentationSource.FromVisual(this);
            double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? mon.DpiScaleX;
            double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? mon.DpiScaleY;

            int cx = mon.WorkRect.Left + (mon.WorkRect.Width - (int)(ActualWidth * dpiX)) / 2;
            int cy = mon.WorkRect.Top + (mon.WorkRect.Height - (int)(ActualHeight * dpiY)) / 2;
            var clamped = DisplayTopology.ClampIntoWorkArea(cx, cy, (int)(ActualWidth * dpiX), (int)(ActualHeight * dpiY), mon.WorkRect);
            Left = clamped.X / dpiX;
            Top = clamped.Y / dpiY;

            SpringAnimator.Shared.SpringPopIn(FrameBorder, 0.78, 12, 0, SpringConfig.Bouncy);
        };
    }

    public void SetClickThrough(bool enable)
    {
        IsClickThrough = enable;
        WindowBackdropService.SetClickThrough(this, enable);
        if (enable)
        {
            HoverBar.Visibility = Visibility.Collapsed;
            FrameBorder.Opacity = Math.Min(_opacityVal, 0.68);
            string unlockChord = _settings.GetHotkey("TogglePinClickThrough");
            ShowBadge(string.IsNullOrWhiteSpace(unlockChord)
                ? "Click-through ON · Tray to unlock"
                : $"Click-through ON · {unlockChord} or Tray to unlock");
        }
        else
        {
            FrameBorder.Opacity = _opacityVal;
            ShowBadge("Unlocked");
        }
    }

    private void OnEnableClickThrough(object sender, RoutedEventArgs e) => SetClickThrough(true);

    private void OnHostMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (IsClickThrough) return;
        HoverBar.Visibility = Visibility.Visible;
        SpringAnimator.Shared.SpringPopIn(HoverBar, 0.88, -6, 0, SpringConfig.Snappy);
    }

    private void OnHostMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_resizing)
            HoverBar.Visibility = Visibility.Collapsed;
    }

    private void OnDragWindow(object sender, MouseButtonEventArgs e)
    {
        if (_resizing || IsClickThrough) return;
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnResizeDown(object sender, MouseButtonEventArgs e)
    {
        _resizing = true;
        _resizeStartScreen = PointToScreen(e.GetPosition(this));
        _resizeStartWidth = PinImage.Width;
        ResizeGrip.CaptureMouse();
        e.Handled = true;
    }

    private void OnResizeMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_resizing) return;
        var cur = PointToScreen(e.GetPosition(this));
        var src = PresentationSource.FromVisual(this);
        double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dx = (cur.X - _resizeStartScreen.X) / dpiX;
        double newW = Math.Clamp(_resizeStartWidth + dx, 80, Math.Max(400, _bitmap.PixelWidth * 3));
        _zoom = newW / _baseWidth;
        PinImage.Width = _baseWidth * _zoom;
        PinImage.Height = _baseHeight * _zoom;
        UpdateScalingMode();
        ShowBadge($"{Math.Round(PinImage.Width)} × {Math.Round(PinImage.Height)}");
    }

    private void OnResizeUp(object sender, MouseButtonEventArgs e)
    {
        if (!_resizing) return;
        _resizing = false;
        ResizeGrip.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e) => _onEditRequested(_bitmap);

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (IsClickThrough) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _opacityVal = Math.Clamp(_opacityVal + (e.Delta > 0 ? 0.08 : -0.08), 0.22, 1.0);
            FrameBorder.Opacity = _opacityVal;
            OpacitySlider.Value = _opacityVal;
            ShowBadge($"Opacity {Math.Round(_opacityVal * 100)}%");
            return;
        }

        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.1 : 0.91), 0.25, 3.5);
        PinImage.Width = _baseWidth * _zoom;
        PinImage.Height = _baseHeight * _zoom;
        UpdateScalingMode();
        ShowBadge($"{Math.Round(_zoom * 100)}%");
    }

    private void OnOpacitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FrameBorder is null || IsClickThrough) return;
        _opacityVal = e.NewValue;
        FrameBorder.Opacity = _opacityVal;
    }

    private void UpdateScalingMode()
    {
        bool exact1To1 = Math.Abs(PinImage.Width - _bitmap.PixelWidth) < 0.5 && Math.Abs(PinImage.Height - _bitmap.PixelHeight) < 0.5;
        RenderOptions.SetBitmapScalingMode(PinImage, exact1To1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
    }

    private void ShowBadge(string text)
    {
        BadgeText.Text = text;
        BadgePill.Visibility = Visibility.Visible;
        _badgeTimer.Stop();
        _badgeTimer.Start();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        ShowBadge(FrameBitmapBridge.TryCopyToClipboard(_bitmap, out _) ? "Copied lossless PNG" : "Clipboard busy — try again");
    }

    private void OnOcrClick(object sender, RoutedEventArgs e) => _onOcrRequested(_bitmap);
    private void OnEditClick(object sender, RoutedEventArgs e) => _onEditRequested(_bitmap);

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var profile = _settings.ActiveImageProfile;
            string path = _nextOutputPath(profile.Extension);
            FrameBitmapBridge.SaveBitmap(_bitmap, path, profile.JpegQuality);
            ShowBadge($"Saved {profile.ShortLabel}");
        }
        catch (Exception ex)
        {
            ShotSense.Core.Diagnostics.AppLogger.Error("Pin", "Failed saving pinned capture", ex);
            ShowBadge($"Save failed: {ex.Message}");
        }
    }

    private void OnToggleTopmost(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem mi)
            Topmost = mi.IsChecked;
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        _zoom = 1.0;
        _opacityVal = 1.0;
        OpacitySlider.Value = 1.0;
        PinImage.Width = _baseWidth;
        PinImage.Height = _baseHeight;
        FrameBorder.Opacity = 1.0;
        UpdateScalingMode();
        ShowBadge("Reset 100%");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        SpringAnimator.Shared.SpringPopOut(FrameBorder, Close);

    private void OnCloseAllClick(object sender, RoutedEventArgs e) => _onCloseAll();

    internal string TestBadgeText => BadgeText.Text;
    internal double TestPinWidth => PinImage.Width;
    internal double TestFrameOpacity => FrameBorder.Opacity;
    internal void TestSetOpacity(double val) => OpacitySlider.Value = val;
    internal void TestReset() => OnResetClick(this, new RoutedEventArgs());
    internal void TestSave() => OnSaveClick(this, new RoutedEventArgs());
}
