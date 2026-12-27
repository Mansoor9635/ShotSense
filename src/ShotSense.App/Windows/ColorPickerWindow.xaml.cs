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
    private readonly IReadOnlyList<string> _recentColors;
    private WriteableBitmap? _zoomBitmap;
    private double _dpiX = 1.0;
    private double _dpiY = 1.0;
    private ColorInfo _current;

    public string? PickedFormattedColor { get; private set; }
    public string? PickedHex { get; private set; }

    public ColorPickerWindow(
        CaptureFrame frame,
        Win32Native.RECT bounds,
        IReadOnlyList<string> recentColors,
        Action<string> onColorPicked)
    {
        InitializeComponent();
        _frame = frame;
        _bounds = bounds;
        _recentColors = recentColors;
        _onColorPicked = onColorPicked;

        BackdropImage.Source = FrameBitmapBridge.ToBitmapSource(frame);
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
            SpringAnimator.Shared.SpringPopIn(HintPill, 0.86, -12, 0, SpringConfig.FloatingToolbar);
            SpringAnimator.Shared.SpringPopIn(HistoryPill, 0.86, 12, 0.05, SpringConfig.FloatingToolbar);
            Activate();
            Focus();
        };
    }

    private void BuildRecentSwatches()
    {
        RecentSwatchesPanel.Children.Clear();
        foreach (var hex in _recentColors.Take(8))
        {
            var col = FrameBitmapBridge.ParseHexColor(hex, Colors.Cyan);
            RecentSwatchesPanel.Children.Add(new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(5),
                Margin = new Thickness(3, 0, 3, 0),
                Background = new SolidColorBrush(col),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139)),
                BorderThickness = new Thickness(1)
            });
        }
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var dip = e.GetPosition(RootGrid);
        const int radius = 7;
        const int patch = radius * 2 + 1;
        _zoomBitmap ??= new WriteableBitmap(patch, patch, 96, 96, PixelFormats.Bgra32, null);

        int cx = Math.Clamp((int)Math.Round(dip.X * _dpiX), 0, _frame.Width - 1);
        int cy = Math.Clamp((int)Math.Round(dip.Y * _dpiY), 0, _frame.Height - 1);

        byte[] buf = new byte[patch * patch * 4];
        for (int dy = -radius; dy <= radius; dy++)
        {
            int sy = Math.Clamp(cy + dy, 0, _frame.Height - 1);
            for (int dx = -radius; dx <= radius; dx++)
            {
                int sx = Math.Clamp(cx + dx, 0, _frame.Width - 1);
                var p = _frame.GetPixel(sx, sy);
                int idx = ((dy + radius) * patch + (dx + radius)) * 4;
                buf[idx] = p.B; buf[idx + 1] = p.G; buf[idx + 2] = p.R; buf[idx + 3] = 255;
            }
        }
        _zoomBitmap.WritePixels(new Int32Rect(0, 0, patch, patch), buf, patch * 4, 0);
        ZoomImage.Source = _zoomBitmap;

        var center = _frame.GetPixel(cx, cy);
        _current = new ColorInfo(center.R, center.G, center.B);
        ColorSwatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(center.R, center.G, center.B));
        HexText.Text = _current.Hex;
        RgbText.Text = _current.Rgb;
        HslText.Text = _current.HslString;
        CmykText.Text = _current.CmykString;
        double cw = _current.ContrastRatio(new ColorInfo(255, 255, 255));
        double cb = _current.ContrastRatio(new ColorInfo(0, 0, 0));
        ContrastText.Text = $"W {cw:F1}:1 • B {cb:F1}:1";

        double lx = dip.X + 24;
        double ly = dip.Y + 24;
        if (lx + 168 > Width) lx = dip.X - 178;
        if (ly + 260 > Height) ly = dip.Y - 268;
        InspectorCard.Margin = new Thickness(lx, ly, 0, 0);
    }

    private void OnLeftClick(object sender, MouseButtonEventArgs e)
    {
        PickedHex = _current.Hex;
        PickedFormattedColor = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? _current.Rgb : _current.Hex;
        System.Windows.Clipboard.SetText(PickedFormattedColor);
        _onColorPicked(_current.Hex);
        DialogResult = true;
        Close();
    }

    private void OnRightClick(object sender, MouseButtonEventArgs e)
    {
        PickedHex = _current.Hex;
        PickedFormattedColor = _current.HslString;
        System.Windows.Clipboard.SetText(PickedFormattedColor);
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
}
