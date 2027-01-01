using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Effects;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public partial class RulerWindow : Window
{
    private readonly CaptureFrame _snapshot;
    private readonly Win32Native.RECT _virtualBounds;
    private readonly AppSettings? _settings;
    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private bool _vertical;
    private bool _draggingCaliper;
    private bool _draggingRuler;
    private System.Windows.Point _rulerDragOffset;
    private System.Windows.Point _caliperStart;
    private System.Windows.Point _caliperEnd;
    private string _lastMeasurement = "520 px";

    public RulerWindow(CaptureFrame snapshot, Win32Native.RECT virtualBounds, AppSettings? settings = null)
    {
        InitializeComponent();
        _snapshot = snapshot;
        _virtualBounds = virtualBounds;
        _settings = settings;

        Loaded += (_, _) =>
        {
            if (_settings is not null)
                WindowBackdropService.SetExcludedFromCapture(this, _settings.ExcludeOwnUiFromCapture);
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget is not null)
            {
                _dpiX = src.CompositionTarget.TransformToDevice.M11;
                _dpiY = src.CompositionTarget.TransformToDevice.M22;
            }
            Left = _virtualBounds.Left / _dpiX;
            Top = _virtualBounds.Top / _dpiY;
            Width = _virtualBounds.Width / _dpiX;
            Height = _virtualBounds.Height / _dpiY;

            Canvas.SetLeft(RulerBar, Math.Max(40, (Width - RulerBar.Width) / 2));
            Canvas.SetTop(RulerBar, Math.Max(40, (Height - RulerBar.Height) / 2));
            DrawTicks();
            SpringAnimator.Shared.SpringPopIn(RulerBar, 0.85, 16, 0, SpringConfig.FloatingToolbar);
            Activate();
            Focus();
        };
    }

    private void DrawTicks()
    {
        TicksCanvas.Children.Clear();
        double outerDipLen = _vertical ? RulerBar.Height : RulerBar.Width;
        double dipLen = Math.Max(40, outerDipLen - 20);
        double scale = _vertical ? _dpiY : _dpiX;
        if (scale <= 0) scale = 1.0;
        int totalOuterPx = (int)Math.Round(outerDipLen * scale);
        int tickPxMax = (int)Math.Floor(dipLen * scale);
        var minor = (System.Windows.Media.Brush)FindResource("Brush.TextMuted");
        var major = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var textBrush = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        // Render tick marks & labels in exact physical pixels inset cleanly inside rounded corners
        for (int px = 0; px <= tickPxMax; px += 10)
        {
            double pos = px / scale;
            bool is50 = px % 50 == 0;
            bool is100 = px % 100 == 0;
            double tickLen = is100 ? 18 : (is50 ? 12 : 7);

            var line = _vertical
                ? new Line { X1 = 0, Y1 = pos, X2 = tickLen, Y2 = pos, Stroke = is50 ? major : minor, StrokeThickness = is50 ? 1.4 : 1 }
                : new Line { X1 = pos, Y1 = 0, X2 = pos, Y2 = tickLen, Stroke = is50 ? major : minor, StrokeThickness = is50 ? 1.4 : 1 };
            TicksCanvas.Children.Add(line);

            if (is50 && px > 0 && pos < dipLen - 16)
            {
                var lbl = new TextBlock
                {
                    Text = px.ToString(CultureInfo.InvariantCulture),
                    Foreground = textBrush,
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                    FontSize = 9.5
                };
                if (_vertical)
                {
                    Canvas.SetLeft(lbl, tickLen + 4);
                    Canvas.SetTop(lbl, pos - 6);
                }
                else
                {
                    Canvas.SetLeft(lbl, pos - 8);
                    Canvas.SetTop(lbl, tickLen + 1);
                }
                TicksCanvas.Children.Add(lbl);
            }
        }

        RulerReadout.Text = $"{totalOuterPx} px";
    }

    private void OnRulerBarDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsDescendantOfButton(dep))
            return;
        _draggingRuler = true;
        var pt = e.GetPosition(OverlayCanvas);
        _rulerDragOffset = new System.Windows.Point(pt.X - Canvas.GetLeft(RulerBar), pt.Y - Canvas.GetTop(RulerBar));
        RulerBar.CaptureMouse();
        e.Handled = true;
    }

    private void OnRulerBarMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_draggingRuler) return;
        var pt = e.GetPosition(OverlayCanvas);
        double nx = Math.Clamp(pt.X - _rulerDragOffset.X, 0, Math.Max(0, Width - RulerBar.Width));
        double ny = Math.Clamp(pt.Y - _rulerDragOffset.Y, 0, Math.Max(0, Height - RulerBar.Height));
        Canvas.SetLeft(RulerBar, nx);
        Canvas.SetTop(RulerBar, ny);
    }

    private void OnRulerBarUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingRuler) return;
        _draggingRuler = false;
        RulerBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private static bool IsDescendantOfButton(DependencyObject node)
    {
        DependencyObject? cur = node;
        while (cur is not null)
        {
            if (cur is System.Windows.Controls.Primitives.ButtonBase) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsDescendantOf(dep, RulerBar))
            return;

        _caliperStart = SnapPoint(e.GetPosition(OverlayCanvas));
        _caliperEnd = _caliperStart;
        _draggingCaliper = true;
        UpdateCaliperVisuals();
        RootGrid.CaptureMouse();
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_draggingCaliper) return;
        _caliperEnd = SnapPoint(e.GetPosition(OverlayCanvas));
        UpdateCaliperVisuals();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_draggingCaliper) return;
        _draggingCaliper = false;
        RootGrid.ReleaseMouseCapture();
    }

    private System.Windows.Point SnapPoint(System.Windows.Point dip)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            return dip;

        // Alt enables luminance-edge snapping using the underlying desktop snapshot!
        int px = Math.Clamp((int)Math.Round(dip.X * _dpiX), 0, _snapshot.Width - 1);
        int py = Math.Clamp((int)Math.Round(dip.Y * _dpiY), 0, _snapshot.Height - 1);
        int sx = PixelEffects.FindNearestEdgeX(_snapshot, px, py, 20, 20);
        int sy = PixelEffects.FindNearestEdgeY(_snapshot, px, py, 20, 20);
        return new System.Windows.Point(sx / _dpiX, sy / _dpiY);
    }

    private void UpdateCaliperVisuals()
    {
        double dxPx = Math.Abs(_caliperEnd.X - _caliperStart.X) * _dpiX;
        double dyPx = Math.Abs(_caliperEnd.Y - _caliperStart.Y) * _dpiY;
        double distPx = Math.Sqrt(dxPx * dxPx + dyPx * dyPx);
        double angle = Math.Atan2(_caliperEnd.Y - _caliperStart.Y, _caliperEnd.X - _caliperStart.X) * (180.0 / Math.PI);

        CaliperLine.X1 = _caliperStart.X;
        CaliperLine.Y1 = _caliperStart.Y;
        CaliperLine.X2 = _caliperEnd.X;
        CaliperLine.Y2 = _caliperEnd.Y;
        CaliperLine.Visibility = Visibility.Visible;

        GuideX.X1 = _caliperStart.X; GuideX.Y1 = _caliperStart.Y;
        GuideX.X2 = _caliperEnd.X; GuideX.Y2 = _caliperStart.Y;
        GuideX.Visibility = Visibility.Visible;

        GuideY.X1 = _caliperEnd.X; GuideY.Y1 = _caliperStart.Y;
        GuideY.X2 = _caliperEnd.X; GuideY.Y2 = _caliperEnd.Y;
        GuideY.Visibility = Visibility.Visible;

        Canvas.SetLeft(DotStart, _caliperStart.X - 4.5);
        Canvas.SetTop(DotStart, _caliperStart.Y - 4.5);
        DotStart.Visibility = Visibility.Visible;

        Canvas.SetLeft(DotEnd, _caliperEnd.X - 4.5);
        Canvas.SetTop(DotEnd, _caliperEnd.Y - 4.5);
        DotEnd.Visibility = Visibility.Visible;

        _lastMeasurement = $"d={distPx:F1}px  Δx={dxPx:F0}px  Δy={dyPx:F0}px  {angle:F1}°";
        CaliperText.Text = _lastMeasurement;
        CaliperPill.Visibility = Visibility.Visible;
        Canvas.SetLeft(CaliperPill, Math.Clamp((_caliperStart.X + _caliperEnd.X) / 2 + 12, 8, Math.Max(8, Width - 260)));
        Canvas.SetTop(CaliperPill, Math.Clamp((_caliperStart.Y + _caliperEnd.Y) / 2 - 34, 8, Math.Max(8, Height - 44)));
    }

    private void OnRotateClick(object sender, RoutedEventArgs e)
    {
        _vertical = !_vertical;
        RulerBar.Width = _vertical ? 175 : 520;
        RulerBar.Height = _vertical ? 520 : 74;
        double nx = Math.Clamp(Canvas.GetLeft(RulerBar), 0, Math.Max(0, Width - RulerBar.Width));
        double ny = Math.Clamp(Canvas.GetTop(RulerBar), 0, Math.Max(0, Height - RulerBar.Height));
        Canvas.SetLeft(RulerBar, nx);
        Canvas.SetTop(RulerBar, ny);
        DrawTicks();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        RulerReadout.Text = FrameBitmapBridge.TryCopyText(_lastMeasurement)
            ? $"Copied: {_lastMeasurement}"
            : "Clipboard busy — try again";
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
    private void OnRightClick(object sender, MouseButtonEventArgs e) => Close();

    private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.R || e.Key == Key.Space) OnRotateClick(sender, e);
        else if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) OnCopyClick(sender, e);
    }

    private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        DependencyObject? cur = node;
        while (cur is not null)
        {
            if (cur == ancestor) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    internal void TestRotate() => OnRotateClick(this, new RoutedEventArgs());
    internal void TestSetCaliper(System.Windows.Point start, System.Windows.Point end)
    {
        _caliperStart = start;
        _caliperEnd = end;
        UpdateCaliperVisuals();
    }
    internal bool TestIsVertical => _vertical;
    internal string TestLastMeasurement => _lastMeasurement;
    internal double TestDpiX => _dpiX;
    internal double TestDpiY => _dpiY;
    internal int TestTickCount => TicksCanvas.Children.OfType<Line>().Count();
}
