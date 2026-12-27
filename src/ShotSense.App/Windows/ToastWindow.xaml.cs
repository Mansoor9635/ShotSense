using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public enum ToastKind
{
    Success,
    Info,
    Warning
}

public partial class ToastWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Action? _onAction;
    private readonly DispatcherTimer _autoCloseTimer;
    private readonly Action<ToastWindow> _onClosedCallback;
    private bool _closing;

    public ToastWindow(
        AppSettings settings,
        string title,
        string message,
        ToastKind kind,
        string? swatchHex,
        string? actionLabel,
        Action? onAction,
        int durationMs,
        Action<ToastWindow> onClosedCallback)
    {
        InitializeComponent();
        _settings = settings;
        _onAction = onAction;
        _onClosedCallback = onClosedCallback;

        TitleText.Text = title;
        BodyText.Text = message;
        BodyText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(swatchHex))
        {
            IconBadge.Visibility = Visibility.Collapsed;
            ColorSwatch.Visibility = Visibility.Visible;
            ColorSwatch.Background = new SolidColorBrush(FrameBitmapBridge.ParseHexColor(swatchHex, Colors.DodgerBlue));
        }
        else
        {
            var (glyphKey, tintKey, fgKey) = kind switch
            {
                ToastKind.Warning => ("Glyph.Warning", "Brush.WarningTint", "Brush.Warning"),
                ToastKind.Info => ("Glyph.Info", "Brush.AccentTint", "Brush.Accent"),
                _ => ("Glyph.Check", "Brush.SuccessTint", "Brush.Success")
            };
            IconGlyph.Text = (string)FindResource(glyphKey);
            IconBadge.Background = (System.Windows.Media.Brush)FindResource(tintKey);
            IconGlyph.Foreground = (System.Windows.Media.Brush)FindResource(fgKey);
        }

        if (!string.IsNullOrWhiteSpace(actionLabel) && onAction is not null)
        {
            ActionBtn.Content = actionLabel;
            ActionBtn.Visibility = Visibility.Visible;
        }

        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Clamp(durationMs, 1500, 6000)) };
        _autoCloseTimer.Tick += (_, _) => Dismiss();

        Loaded += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            // Never steal focus or appear in Alt+Tab or screenshots/recordings!
            int ex = Win32Native.GetWindowLongW(hwnd, Win32Native.GWL_EXSTYLE);
            Win32Native.SetWindowLongW(hwnd, Win32Native.GWL_EXSTYLE, ex | Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TOOLWINDOW);
            WindowBackdropService.Apply(this, BackdropKind.TransientAcrylic, _settings, excludeFromCapture: true);

            SpringAnimator.Shared.SpringPopIn(Card, fromScale: 0.88, offsetY: 16, config: SpringConfig.FloatingToolbar);
            _autoCloseTimer.Start();
        };

        Closed += (_, _) =>
        {
            _autoCloseTimer.Stop();
            _onClosedCallback(this);
        };
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        _autoCloseTimer.Stop();
        SpringAnimator.Shared.SpringPopOut(Card, Close, toScale: 0.92, offsetY: 10);
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _onAction?.Invoke();
        Dismiss();
    }

    private void OnDismissClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Dismiss();
    }

    private void OnCardClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_onAction is not null && ActionBtn.Visibility == Visibility.Visible)
        {
            _onAction();
            Dismiss();
        }
        else
        {
            Dismiss();
        }
    }
}
