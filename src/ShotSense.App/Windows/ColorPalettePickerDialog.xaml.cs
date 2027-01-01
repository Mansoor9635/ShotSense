using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

/// <summary>
/// Full Liquid Glass HSV + RGB + Hex colour picker dialog for ShotSense custom palettes.
/// Zero external libraries; live-updates the parent window as colours are dragged if desired.
/// </summary>
public partial class ColorPalettePickerDialog : Window
{
    private static readonly string[] QuickSwatches =
    [
        "#14B8A6", "#0F766E", "#8B5CF6", "#F43F5E", "#F59E0B", "#10B981",
        "#4CA3FF", "#0067C0", "#E2E8F0", "#181C24", "#111419", "#FFFFFF"
    ];

    private readonly string _compareAgainstHex;
    private readonly Action<string>? _onLiveChange;
    private double _h; // 0..360
    private double _s; // 0..1
    private double _v; // 0..1
    private bool _syncing;
    private bool _svDragging;
    private bool _hueDragging;

    public string SelectedHex { get; private set; }
    private readonly string _originalHex;

    public ColorPalettePickerDialog(
        string roleLabel,
        string initialHex,
        string compareAgainstHex,
        Action<string>? onLiveChange = null)
    {
        InitializeComponent();
        TitleLabel.Text = $"Pick {roleLabel}";
        _originalHex = ColorPalettePresets.NormalizeHex(initialHex, "#14B8A6");
        SelectedHex = _originalHex;
        _compareAgainstHex = ColorPalettePresets.NormalizeHex(compareAgainstHex, "#111419");
        _onLiveChange = onLiveChange;

        OldSwatch.Fill = new SolidColorBrush(ParseColor(_originalHex));
        BuildQuickSwatches();

        Loaded += (_, _) => SetFromHex(_originalHex, invokeLive: false);
    }

    private void BuildQuickSwatches()
    {
        foreach (string hex in QuickSwatches)
        {
            var btn = new Button
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 6, 4),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = new SolidColorBrush(ParseColor(hex)),
                BorderBrush = (System.Windows.Media.Brush)FindResource("Brush.BorderStrong"),
                BorderThickness = new Thickness(1),
                ToolTip = hex
            };
            System.Windows.Automation.AutomationProperties.SetName(btn, $"Quick swatch {hex}");
            var tmpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            tmpl.VisualTree = bd;
            btn.Template = tmpl;
            btn.Click += (_, _) => SetFromHex(hex, invokeLive: true);
            QuickSwatchesPanel.Children.Add(btn);
        }
    }

    private void SetFromHex(string hex, bool invokeLive)
    {
        if (!ColorPalettePresets.TryParseRgb(hex, out byte r, out byte g, out byte b)) return;
        RgbToHsv(r, g, b, out _h, out _s, out _v);
        SyncUiFromHsv(updateHexBox: true, invokeLive: invokeLive);
    }

    private void SyncUiFromHsv(bool updateHexBox, bool invokeLive)
    {
        _syncing = true;
        try
        {
            var (r, g, b) = HsvToRgb(_h, _s, _v);
            SelectedHex = $"#{r:X2}{g:X2}{b:X2}";

            var (hr, hg, hb) = HsvToRgb(_h, 1.0, 1.0);
            SvHueBg.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(hr, hg, hb));
            NewSwatch.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));

            double svW = Math.Max(1, SvHost.ActualWidth > 0 ? SvHost.ActualWidth : 348);
            double svH = Math.Max(1, SvHost.ActualHeight > 0 ? SvHost.ActualHeight : 176);
            Canvas.SetLeft(SvThumb, Math.Clamp(_s * svW - 7, 0, Math.Max(0, svW - 14)));
            Canvas.SetTop(SvThumb, Math.Clamp((1.0 - _v) * svH - 7, 0, Math.Max(0, svH - 14)));

            double hueW = Math.Max(1, HueHost.ActualWidth > 0 ? HueHost.ActualWidth : 324);
            Canvas.SetLeft(HueThumb, Math.Clamp((_h / 360.0) * hueW - 4, 0, hueW - 8));

            SliderR.Value = r;
            SliderG.Value = g;
            SliderB.Value = b;
            ValR.Text = r.ToString();
            ValG.Text = g.ToString();
            ValB.Text = b.ToString();

            if (updateHexBox)
                HexBox.Text = SelectedHex;

            double ratio = ColorPalettePresets.ContrastRatio(SelectedHex, _compareAgainstHex);
            ContrastText.Text = $"{ratio:F1}:1";

            if (invokeLive)
                _onLiveChange?.Invoke(SelectedHex);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnPickerSurfaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded) return;
        SyncUiFromHsv(updateHexBox: false, invokeLive: false);
    }

    private void OnSvDown(object sender, MouseButtonEventArgs e)
    {
        _svDragging = true;
        SvHost.CaptureMouse();
        UpdateSv(e.GetPosition(SvHost));
        e.Handled = true;
    }

    private void OnSvMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_svDragging) return;
        UpdateSv(e.GetPosition(SvHost));
    }

    private void OnSvUp(object sender, MouseButtonEventArgs e)
    {
        _svDragging = false;
        SvHost.ReleaseMouseCapture();
    }

    private void UpdateSv(System.Windows.Point pt)
    {
        double w = Math.Max(1, SvHost.ActualWidth);
        double h = Math.Max(1, SvHost.ActualHeight);
        _s = Math.Clamp(pt.X / w, 0.0, 1.0);
        _v = Math.Clamp(1.0 - pt.Y / h, 0.0, 1.0);
        SyncUiFromHsv(updateHexBox: true, invokeLive: true);
    }

    private void OnHueDown(object sender, MouseButtonEventArgs e)
    {
        _hueDragging = true;
        HueHost.CaptureMouse();
        UpdateHue(e.GetPosition(HueHost));
        e.Handled = true;
    }

    private void OnHueMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_hueDragging) return;
        UpdateHue(e.GetPosition(HueHost));
    }

    private void OnHueUp(object sender, MouseButtonEventArgs e)
    {
        _hueDragging = false;
        HueHost.ReleaseMouseCapture();
    }

    private void UpdateHue(System.Windows.Point pt)
    {
        double w = Math.Max(1, HueHost.ActualWidth);
        _h = Math.Clamp(pt.X / w, 0.0, 0.9999) * 360.0;
        SyncUiFromHsv(updateHexBox: true, invokeLive: true);
    }

    private void OnRgbChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        byte r = (byte)Math.Round(SliderR.Value);
        byte g = (byte)Math.Round(SliderG.Value);
        byte b = (byte)Math.Round(SliderB.Value);
        RgbToHsv(r, g, b, out _h, out _s, out _v);
        SyncUiFromHsv(updateHexBox: true, invokeLive: true);
    }

    private void OnHexChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        string txt = HexBox.Text.Trim();
        if ((txt.Length == 6 || txt.Length == 7) && ColorPalettePresets.TryParseRgb(txt, out byte r, out byte g, out byte b))
        {
            RgbToHsv(r, g, b, out _h, out _s, out _v);
            SyncUiFromHsv(updateHexBox: false, invokeLive: true);
        }
    }

    private void OnOkClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        SelectedHex = _originalHex;
        DialogResult = false;
        Close();
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private static System.Windows.Media.Color ParseColor(string hex) =>
        ColorPalettePresets.TryParseRgb(hex, out byte r, out byte g, out byte b)
            ? System.Windows.Media.Color.FromRgb(r, g, b)
            : Colors.Teal;

    private static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = v - c;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return (
            (byte)Math.Clamp(Math.Round((r + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255), 0, 255));
    }

    private static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v)
    {
        double rd = r / 255.0, gd = g / 255.0, bd = b / 255.0;
        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        double delta = max - min;

        v = max;
        s = max == 0 ? 0 : delta / max;
        if (delta == 0) h = 0;
        else if (max == rd) h = 60.0 * (((gd - bd) / delta + 6.0) % 6.0);
        else if (max == gd) h = 60.0 * (((bd - rd) / delta) + 2.0);
        else h = 60.0 * (((rd - gd) / delta) + 4.0);
    }
}
