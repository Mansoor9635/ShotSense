using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShotSense.App.Rendering;
using ShotSense.Core.Capture;
using ShotSense.Core.Effects;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;

namespace ShotSense.App.Windows;

public partial class ColorPickerWindow : Window
{
    private readonly CaptureFrame _frame;
    private readonly Win32Native.RECT _bounds;
    private readonly Action<string> _onColorPicked;
    private readonly Action<string>? _onRemoveRecent;
    private readonly Action? _onClearRecent;
    private readonly Action<string>? _onFormatChanged;
    private readonly List<string> _recentColors;
    private string _copyFormat;

    private const int Radius = 7;
    private const int Patch = Radius * 2 + 1;
    private readonly byte[] _buf = new byte[Patch * Patch * 4];
    private readonly WriteableBitmap _zoomBitmap = new(Patch, Patch, 96, 96, PixelFormats.Bgra32, null);

    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private ColorInfo _current;

    public string? PickedFormattedColor { get; private set; }
    public string? PickedHex { get; private set; }

    public ColorPickerWindow(
        CaptureFrame frame,
        Win32Native.RECT bounds,
        IReadOnlyList<string> recentColors,
        Action<string> onColorPicked,
        string initialCopyFormat = "HEX",
        Action<string>? onRemoveRecent = null,
        Action? onClearRecent = null,
        Action<string>? onFormatChanged = null)
    {
        InitializeComponent();
        _frame = frame;
        _bounds = bounds;
        _recentColors = recentColors.ToList();
        _onColorPicked = onColorPicked;
        _onRemoveRecent = onRemoveRecent;
        _onClearRecent = onClearRecent;
        _onFormatChanged = onFormatChanged;
        _copyFormat = string.IsNullOrWhiteSpace(initialCopyFormat) ? "HEX" : initialCopyFormat.ToUpperInvariant();

        BackdropImage.Source = FrameBitmapBridge.ToBitmapSource(frame);
        ZoomImage.Source = _zoomBitmap;
        HighlightCopyFormat();
        BuildRecentSwatches();

        Loaded += (_, _) =>
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget is not null)
            {
                _dpiX = src.CompositionTarget.TransformToDevice.M11;
                _dpiY = src.CompositionTarget.TransformToDevice.M22;
            }
            Left = _bounds.Left / _dpiX;
            Top = _bounds.Top / _dpiY;
            Width = _bounds.Width / _dpiX;
            Height = _bounds.Height / _dpiY;
            SpringAnimator.Shared.SpringPopIn(HintPill, 0.9, -10, 0, SpringConfig.FloatingToolbar);
            SpringAnimator.Shared.SpringPopIn(HistoryPill, 0.9, 10, 0.04, SpringConfig.FloatingToolbar);
            Activate();
            Focus();
        };
    }

    private void BuildRecentSwatches()
    {
        RecentSwatchesPanel.Children.Clear();
        BtnClearHistory.Visibility = _recentColors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var hex in _recentColors.Take(10))
        {
            var col = FrameBitmapBridge.ParseHexColor(hex, Colors.DodgerBlue);
            var btn = new Button
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(3, 0, 3, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"Click to copy {hex} · Right-click to remove",
                Background = new SolidColorBrush(col),
                BorderBrush = (System.Windows.Media.Brush)FindResource("Brush.BorderStrong"),
                BorderThickness = new Thickness(1)
            };
            var tmpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            tmpl.VisualTree = bd;
            btn.Template = tmpl;
            btn.Click += (_, e) =>
            {
                e.Handled = true;
                PickedHex = hex;
                PickedFormattedColor = hex;
                FrameBitmapBridge.TryCopyText(hex);
                DialogResult = true;
                Close();
            };
            btn.MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                _recentColors.RemoveAll(c => string.Equals(c, hex, StringComparison.OrdinalIgnoreCase));
                _onRemoveRecent?.Invoke(hex);
                BuildRecentSwatches();
            };
            RecentSwatchesPanel.Children.Add(btn);
        }
    }

    private void HighlightCopyFormat()
    {
        var accentTint = (System.Windows.Media.Brush)FindResource("Brush.AccentTint");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var primary = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");
        foreach (var btn in CopyFormatStrip.Children.OfType<Button>())
        {
            bool active = string.Equals(btn.Tag as string, _copyFormat, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? accentTint : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = active ? accent : primary;
        }
    }

    private void OnCopyFormatClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button btn || btn.Tag is not string fmt) return;
        _copyFormat = fmt;
        HighlightCopyFormat();
        _onFormatChanged?.Invoke(fmt);
    }

    private void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _recentColors.Clear();
        _onClearRecent?.Invoke();
        BuildRecentSwatches();
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var dip = e.GetPosition(RootGrid);
        int cx, cy;
        if (Win32Native.GetCursorPos(out var cur))
        {
            cx = Math.Clamp(cur.X - _bounds.Left, 0, _frame.Width - 1);
            cy = Math.Clamp(cur.Y - _bounds.Top, 0, _frame.Height - 1);
        }
        else
        {
            cx = Math.Clamp((int)Math.Floor(dip.X * _dpiX), 0, _frame.Width - 1);
            cy = Math.Clamp((int)Math.Floor(dip.Y * _dpiY), 0, _frame.Height - 1);
        }

        for (int dy = -Radius; dy <= Radius; dy++)
        {
            int sy = Math.Clamp(cy + dy, 0, _frame.Height - 1);
            for (int dx = -Radius; dx <= Radius; dx++)
            {
                int sx = Math.Clamp(cx + dx, 0, _frame.Width - 1);
                var p = _frame.GetPixel(sx, sy);
                int idx = ((dy + Radius) * Patch + (dx + Radius)) * 4;
                _buf[idx] = p.B; _buf[idx + 1] = p.G; _buf[idx + 2] = p.R; _buf[idx + 3] = 255;
            }
        }
        _zoomBitmap.WritePixels(new Int32Rect(0, 0, Patch, Patch), _buf, Patch * 4, 0);

        var center = _frame.GetPixel(cx, cy);
        _current = new ColorInfo(center.R, center.G, center.B);
        ColorSwatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(center.R, center.G, center.B));
        HexText.Text = _current.Hex;
        RgbText.Text = center.A < 255 ? $"rgba({center.R}, {center.G}, {center.B}, {center.A})" : _current.Rgb;
        HslText.Text = _current.HslString;
        HsvCoordText.Text = $"{_current.HsvString} · {_bounds.Left + cx}, {_bounds.Top + cy}";

        double cw = _current.ContrastRatio(new ColorInfo(255, 255, 255));
        double cb = _current.ContrastRatio(new ColorInfo(0, 0, 0));
        UpdateWcagBadge(WcagWhiteBadge, WcagWhiteText, "W", cw);
        UpdateWcagBadge(WcagBlackBadge, WcagBlackText, "B", cb);
        WcagLargeText.Text = $"Large ≥3:1: W {(cw >= 3.0 ? "AA" : "Fail")} · B {(cb >= 3.0 ? "AA" : "Fail")}";

        double lx = dip.X + 20;
        double ly = dip.Y + 20;
        if (lx + 208 > Width) lx = dip.X - 214;
        if (ly + 286 > Height) ly = dip.Y - 292;
        InspectorCard.Margin = new Thickness(lx, ly, 0, 0);
    }

    private void UpdateWcagBadge(Border badge, TextBlock text, string label, double ratio)
    {
        string grade = ratio >= 7.0 ? "AAA" : (ratio >= 4.5 ? "AA" : "Fail");
        bool pass = ratio >= 4.5;
        text.Text = $"{label} {ratio:F1} {grade}";
        badge.Background = (System.Windows.Media.Brush)FindResource(pass ? "Brush.SuccessTint" : "Brush.DangerTint");
        text.Foreground = (System.Windows.Media.Brush)FindResource(pass ? "Brush.Success" : "Brush.Danger");
    }

    private string FormatCurrentColor() => _copyFormat switch
    {
        "RGB" => _current.Rgb,
        "HSL" => _current.HslString,
        "HSV" => _current.HsvString,
        _ => _current.Hex
    };

    private void OnLeftClick(object sender, MouseButtonEventArgs e)
    {
        if (HintPill.IsMouseOver || HistoryPill.IsMouseOver) return;
        PickedHex = _current.Hex;
        PickedFormattedColor = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? _current.Rgb : FormatCurrentColor();
        FrameBitmapBridge.TryCopyText(PickedFormattedColor);
        _onColorPicked(_current.Hex);
        DialogResult = true;
        Close();
    }

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        PickedHex = _current.Hex;
        PickedFormattedColor = _current.HslString;
        FrameBitmapBridge.TryCopyText(PickedFormattedColor);
        _onColorPicked(_current.Hex);
        DialogResult = true;
        Close();
    }

    private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
        }
    }

    internal void TestSampleAtPixel(int px, int py)
    {
        int cx = Math.Clamp(px, 0, _frame.Width - 1);
        int cy = Math.Clamp(py, 0, _frame.Height - 1);
        for (int dy = -Radius; dy <= Radius; dy++)
        {
            int sy = Math.Clamp(cy + dy, 0, _frame.Height - 1);
            for (int dx = -Radius; dx <= Radius; dx++)
            {
                int sx = Math.Clamp(cx + dx, 0, _frame.Width - 1);
                var p = _frame.GetPixel(sx, sy);
                int idx = ((dy + Radius) * Patch + (dx + Radius)) * 4;
                _buf[idx] = p.B; _buf[idx + 1] = p.G; _buf[idx + 2] = p.R; _buf[idx + 3] = 255;
            }
        }
        _zoomBitmap.WritePixels(new Int32Rect(0, 0, Patch, Patch), _buf, Patch * 4, 0);
        var center = _frame.GetPixel(cx, cy);
        _current = new ColorInfo(center.R, center.G, center.B);
        ColorSwatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(center.R, center.G, center.B));
        HexText.Text = _current.Hex;
        RgbText.Text = center.A < 255 ? $"rgba({center.R}, {center.G}, {center.B}, {center.A})" : _current.Rgb;
        HslText.Text = _current.HslString;
        HsvCoordText.Text = $"{_current.HsvString} · {_bounds.Left + cx}, {_bounds.Top + cy}";
        double cw = _current.ContrastRatio(new ColorInfo(255, 255, 255));
        double cb = _current.ContrastRatio(new ColorInfo(0, 0, 0));
        UpdateWcagBadge(WcagWhiteBadge, WcagWhiteText, "W", cw);
        UpdateWcagBadge(WcagBlackBadge, WcagBlackText, "B", cb);
        WcagLargeText.Text = $"Large ≥3:1: W {(cw >= 3.0 ? "AA" : "Fail")} · B {(cb >= 3.0 ? "AA" : "Fail")}";
        InspectorCard.Margin = new Thickness(Math.Min(cx + 20, Math.Max(8, Width - 220)), Math.Min(cy + 20, Math.Max(8, Height - 300)), 0, 0);
    }
    internal ColorInfo TestCurrentColor => _current;
    internal string TestFormatCurrent() => FormatCurrentColor();
    internal int TestRecentCount => _recentColors.Count;
}
