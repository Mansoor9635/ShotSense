using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Native;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

/// <summary>
/// Draggable translucent floating orb sitting unobtrusively on any live screen edge.
/// Single click pops up the QuickActionMenuWindow right at the orb — zero need to open MainHubWindow!
/// Always excluded from captures (WDA_EXCLUDEFROMCAPTURE).
/// </summary>
public partial class QuickBubbleWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Action<System.Windows.Point> _onSummonMenu;
    private readonly Action _onOpenHub;
    private readonly Action _onHideRequested;

    private bool _dragging;
    private bool _moved;
    private System.Windows.Point _dragStartScreen;
    private double _winStartLeft;
    private double _winStartTop;

    public QuickBubbleWindow(
        AppSettings settings,
        Action<System.Windows.Point> onSummonMenu,
        Action onOpenHub,
        Action onHideRequested)
    {
        InitializeComponent();
        _settings = settings;
        _onSummonMenu = onSummonMenu;
        _onOpenHub = onOpenHub;
        _onHideRequested = onHideRequested;

        Loaded += (_, _) =>
        {
            WindowBackdropService.SetExcludedFromCapture(this, _settings.ExcludeOwnUiFromCapture);
            PlaceDefaultEdge();
        };
    }

    private void PlaceDefaultEdge()
    {
        var mon = DisplayTopology.GetMonitorInfoForPoint(0, 0);
        double dpiX = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double dpiY = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;
        Left = (mon.WorkRect.Right / dpiX) - Width - 8;
        Top = (mon.WorkRect.Top / dpiY) + (mon.WorkRect.Height / dpiY) * 0.42;
    }

    private void OnOrbDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _moved = false;
        Win32Native.GetCursorPos(out var pt);
        _dragStartScreen = new System.Windows.Point(pt.X, pt.Y);
        _winStartLeft = Left;
        _winStartTop = Top;
        Orb.CaptureMouse();
        e.Handled = true;
    }

    private void OnOrbMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_dragging) return;
        Win32Native.GetCursorPos(out var pt);
        var src = PresentationSource.FromVisual(this);
        double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
        double dx = pt.X - _dragStartScreen.X;
        double dy = pt.Y - _dragStartScreen.Y;
        if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
            _moved = true;
        Left = _winStartLeft + dx / dpiX;
        Top = _winStartTop + dy / dpiY;
    }

    private void OnOrbUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        Orb.ReleaseMouseCapture();
        e.Handled = true;

        if (!_moved)
        {
            Win32Native.GetCursorPos(out var pt);
            _onSummonMenu(new System.Windows.Point(pt.X, pt.Y));
        }
    }

    private void OnMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        Orb.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(140)));
        if (!MotionPolicy.ShouldReduceMotion)
        {
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
            OrbScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(1.1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            OrbScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(1.1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }
    }

    private void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        Orb.BeginAnimation(OpacityProperty, new DoubleAnimation(0.84, TimeSpan.FromMilliseconds(220)));
        if (!MotionPolicy.ShouldReduceMotion)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            OrbScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            OrbScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        }
    }

    private void OnOpenMenuClick(object sender, RoutedEventArgs e)
    {
        Win32Native.GetCursorPos(out var pt);
        _onSummonMenu(new System.Windows.Point(pt.X, pt.Y));
    }

    private void OnOpenHubClick(object sender, RoutedEventArgs e) => _onOpenHub();
    private void OnHideClick(object sender, RoutedEventArgs e) => _onHideRequested();
}
