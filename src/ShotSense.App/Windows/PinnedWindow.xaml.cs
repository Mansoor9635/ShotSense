using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.Core.Physics;

namespace ShotSense.App.Windows;

public partial class PinnedWindow : Window
{
    private readonly BitmapSource _bitmap;
    private readonly Action<BitmapSource> _onEditRequested;
    private readonly Action<BitmapSource> _onOcrRequested;
    private readonly Action _onCloseAll;
    private readonly Func<string, string> _nextOutputPath;
    private readonly double _baseWidth;
    private readonly double _baseHeight;
    private readonly DispatcherTimer _badgeTimer;

    private double _zoom = 1.0;
    private double _opacityVal = 1.0;

    public PinnedWindow(
        BitmapSource bitmap,
        string title,
        Func<string, string> nextOutputPath,
        Action<BitmapSource> onEditRequested,
        Action<BitmapSource> onOcrRequested,
        Action onCloseAll)
    {
        InitializeComponent();

        _bitmap = bitmap;
        _nextOutputPath = nextOutputPath;
        _onEditRequested = onEditRequested;
        _onOcrRequested = onOcrRequested;
        _onCloseAll = onCloseAll;
        Title = title;

        // Scale huge pins sensibly to fit nicely while staying crisp
        double maxW = SystemParameters.PrimaryScreenWidth * 0.55;
        double maxH = SystemParameters.PrimaryScreenHeight * 0.55;
        double fit = Math.Min(1.0, Math.Min(maxW / bitmap.PixelWidth, maxH / bitmap.PixelHeight));
        _baseWidth = Math.Max(80, bitmap.PixelWidth * fit);
        _baseHeight = Math.Max(60, bitmap.PixelHeight * fit);

        PinImage.Source = bitmap;
        PinImage.Width = _baseWidth;
        PinImage.Height = _baseHeight;
        RenderOptions.SetBitmapScalingMode(PinImage, Math.Abs(fit - 1.0) < 0.001 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);

        _badgeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        _badgeTimer.Tick += (_, _) =>
        {
            _badgeTimer.Stop();
            BadgePill.Visibility = Visibility.Collapsed;
        };

        Loaded += (_, _) =>
        {
            Left = Math.Max(40, (SystemParameters.PrimaryScreenWidth - ActualWidth) / 2);
            Top = Math.Max(40, (SystemParameters.PrimaryScreenHeight - ActualHeight) / 2);
            SpringAnimator.Shared.SpringPopIn(FrameBorder, 0.72, 18, 0, SpringConfig.Bouncy);
        };
    }

    private void OnHostMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        HoverBar.Visibility = Visibility.Visible;
        SpringAnimator.Shared.SpringPopIn(HoverBar, 0.85, -8, 0, SpringConfig.Snappy);
    }

    private void OnHostMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        HoverBar.Visibility = Visibility.Collapsed;
    }

    private void OnDragWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _onEditRequested(_bitmap);
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _opacityVal = Math.Clamp(_opacityVal + (e.Delta > 0 ? 0.08 : -0.08), 0.22, 1.0);
            FrameBorder.Opacity = _opacityVal;
            ShowBadge($"Opacity {Math.Round(_opacityVal * 100)}%");
            return;
        }

        _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.1 : 0.91), 0.25, 3.5);
        PinImage.Width = _baseWidth * _zoom;
        PinImage.Height = _baseHeight * _zoom;
        bool isExact1To1 = Math.Abs(PinImage.Width - _bitmap.PixelWidth) < 0.5 && Math.Abs(PinImage.Height - _bitmap.PixelHeight) < 0.5;
        RenderOptions.SetBitmapScalingMode(PinImage, isExact1To1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        ShowBadge($"{Math.Round(_zoom * 100)}%");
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
        FrameBitmapBridge.CopyToClipboard(_bitmap);
        ShowBadge("Copied");
    }

    private void OnOcrClick(object sender, RoutedEventArgs e) => _onOcrRequested(_bitmap);
    private void OnEditClick(object sender, RoutedEventArgs e) => _onEditRequested(_bitmap);

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        string path = _nextOutputPath("png");
        FrameBitmapBridge.SavePng(_bitmap, path);
        ShowBadge("Saved PNG");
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
        PinImage.Width = _baseWidth;
        PinImage.Height = _baseHeight;
        FrameBorder.Opacity = 1.0;
        ShowBadge("Reset 100%");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        SpringAnimator.Shared.SpringPopOut(FrameBorder, Close);

    private void OnCloseAllClick(object sender, RoutedEventArgs e) => _onCloseAll();
}
