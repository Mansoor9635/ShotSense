using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ShotSense.App.Models;
using ShotSense.App.Rendering;
using ShotSense.Core.Capture;
using ShotSense.Core.Ocr;
using ShotSense.Core.Physics;

namespace ShotSense.App.Windows;

public partial class AnnotationEditorWindow : Window
{
    private static readonly string[] SwatchHexes = ["#38BDF8", "#F43F5E", "#10B981", "#F59E0B", "#A855F7", "#FFFFFF", "#0F172A"];

    private readonly CaptureFrame _frame;
    private readonly Action<BitmapSource, string> _onPinRequested;
    private readonly Action<string>? _onSavedToFile;
    private readonly string _preferredOcrLang;
    private readonly Func<string, string> _nextOutputPath;
    private AnnotationTool _currentTool = AnnotationTool.Arrow;
    private Button? _selectedToolBtn;
    private double _zoom = 1.0;
    private bool _ocrActive;
    private OcrExtractionResult? _lastOcr;

    public AnnotationEditorWindow(
        CaptureFrame frame,
        IReadOnlyList<AnnotationItem>? initialAnnotations,
        string preferredOcrLang,
        Func<string, string> nextOutputPath,
        Action<BitmapSource, string> onPinRequested,
        Action<string>? onSavedToFile = null)
    {
        InitializeComponent();

        _frame = frame;
        _preferredOcrLang = preferredOcrLang;
        _nextOutputPath = nextOutputPath;
        _onPinRequested = onPinRequested;
        _onSavedToFile = onSavedToFile;

        EditorCanvas.SetBaseFrame(frame);
        EditorCanvas.AttachInlineTextHost(CanvasHost);
        CanvasHost.Width = frame.Width;
        CanvasHost.Height = frame.Height;
        ImageMetaText.Text = $"{frame.Width} × {frame.Height} px";

        if (initialAnnotations is { Count: > 0 })
            EditorCanvas.LoadAnnotations(initialAnnotations);

        EditorCanvas.StateChanged += UpdateUndoRedoButtons;
        EditorCanvas.OcrTextClicked += word =>
        {
            System.Windows.Clipboard.SetText(word);
            StatusText.Text = $"Copied OCR word: \"{word}\"";
        };

        BuildSwatches();
        SelectTool(AnnotationTool.Arrow);
        UpdateUndoRedoButtons();

        Loaded += (_, _) =>
        {
            FitToViewport();
            SpringAnimator.Shared.SpringPopIn((FrameworkElement)Content, 0.94, 18, 0, SpringConfig.Gentle);
        };
    }

    private void BuildSwatches()
    {
        ColorSwatches.Children.Clear();
        foreach (string hex in SwatchHexes)
        {
            var col = FrameBitmapBridge.ParseHexColor(hex, Colors.Cyan);
            var btn = new Button
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(2.5, 0, 2.5, 0),
                Background = new SolidColorBrush(col),
                BorderBrush = col == EditorCanvas.StrokeColor ? System.Windows.Media.Brushes.White : new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)),
                BorderThickness = new Thickness(col == EditorCanvas.StrokeColor ? 2.2 : 1),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = col
            };
            var tmpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            tmpl.VisualTree = bd;
            btn.Template = tmpl;
            btn.Click += (_, _) =>
            {
                EditorCanvas.StrokeColor = col;
                foreach (Button b in ColorSwatches.Children.OfType<Button>())
                {
                    bool active = Equals(b.Tag, col);
                    b.BorderBrush = active ? System.Windows.Media.Brushes.White : new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105));
                    b.BorderThickness = new Thickness(active ? 2.2 : 1);
                }
            };
            SpringAnimator.Shared.AttachHoverSpring(btn, 1.18);
            ColorSwatches.Children.Add(btn);
        }
    }

    private void OnToolButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<AnnotationTool>(tag, out var tool))
            SelectTool(tool);
    }

    private void SelectTool(AnnotationTool tool)
    {
        _currentTool = tool;
        EditorCanvas.SetTool(tool);
        if (_ocrActive)
        {
            _ocrActive = false;
            EditorCanvas.SetOcrOverlay(_lastOcr, false);
        }

        if (_selectedToolBtn is not null)
        {
            _selectedToolBtn.Background = System.Windows.Media.Brushes.Transparent;
            _selectedToolBtn.BorderBrush = System.Windows.Media.Brushes.Transparent;
        }

        _selectedToolBtn = ToolBarPanel.Children.OfType<Button>()
            .FirstOrDefault(b => b.Tag is string t && t == tool.ToString());
        if (_selectedToolBtn is not null)
        {
            _selectedToolBtn.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(80, 56, 189, 248));
            _selectedToolBtn.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));
        }

        bool isEffect = tool is AnnotationTool.Blur or AnnotationTool.Pixelate;
        SliderTitle.Text = isEffect ? (tool == AnnotationTool.Blur ? "Blur" : "Mosaic") : (tool == AnnotationTool.Text || tool == AnnotationTool.StepBadge ? "Font" : "Stroke");
        ParamSlider.Minimum = isEffect ? 6 : (tool is AnnotationTool.Text or AnnotationTool.StepBadge ? 12 : 2);
        ParamSlider.Maximum = isEffect ? 42 : (tool is AnnotationTool.Text or AnnotationTool.StepBadge ? 48 : 18);
        ParamSlider.Value = isEffect ? EditorCanvas.EffectIntensity : (tool is AnnotationTool.Text or AnnotationTool.StepBadge ? EditorCanvas.FontSize : EditorCanvas.Thickness);
    }

    private void OnParamSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (EditorCanvas is null) return;
        if (_currentTool is AnnotationTool.Blur or AnnotationTool.Pixelate)
            EditorCanvas.EffectIntensity = e.NewValue;
        else if (_currentTool is AnnotationTool.Text or AnnotationTool.StepBadge)
            EditorCanvas.FontSize = e.NewValue;
        else
            EditorCanvas.Thickness = e.NewValue;
    }

    private void OnBackdropToggle(object sender, RoutedEventArgs e)
    {
        bool framed = BackdropCheck.IsChecked == true;
        if (framed)
        {
            StudioBackdropBorder.Padding = new Thickness(32);
            StudioBackdropBorder.CornerRadius = new CornerRadius(14);
            StudioBackdropBorder.Background = new LinearGradientBrush(
                System.Windows.Media.Color.FromRgb(17, 24, 39),
                System.Windows.Media.Color.FromRgb(30, 41, 82),
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1));
            ImageClipBorder.CornerRadius = new CornerRadius(12);
        }
        else
        {
            StudioBackdropBorder.Padding = new Thickness(0);
            StudioBackdropBorder.CornerRadius = new CornerRadius(0);
            StudioBackdropBorder.Background = System.Windows.Media.Brushes.Transparent;
            ImageClipBorder.CornerRadius = new CornerRadius(0);
        }
    }

    private async void OnOcrToggleClick(object sender, RoutedEventArgs e)
    {
        if (_ocrActive)
        {
            OnHideOcrClick(sender, e);
            return;
        }

        OcrColumn.Width = new GridLength(300);
        OcrDrawer.Visibility = Visibility.Visible;
        OcrStatusText.Text = "Running Windows.Media.Ocr offline...";
        try
        {
            var flat = EditorCanvas.ExportFlattened(addBackdropFrame: false);
            var ocrFrame = FrameBitmapBridge.FromBitmapSource(flat);
            _lastOcr = await OcrService.RecognizeAsync(ocrFrame, _preferredOcrLang);
            _ocrActive = true;
            EditorCanvas.SetOcrOverlay(_lastOcr, true);
            OcrTextBox.Text = string.IsNullOrEmpty(_lastOcr.FullText) ? "(No text detected)" : _lastOcr.FullText;
            int wordCount = _lastOcr.Lines.Sum(l => l.Words.Count);
            OcrStatusText.Text = $"{wordCount} words  •  {_lastOcr.LanguageTag}  •  Click image words to copy";
            StatusText.Text = $"OCR complete: {wordCount} words extracted.";
        }
        catch (Exception ex)
        {
            OcrStatusText.Text = $"OCR failed: {ex.Message}";
        }
    }

    private void OnHideOcrClick(object sender, RoutedEventArgs e)
    {
        _ocrActive = false;
        EditorCanvas.SetOcrOverlay(null, false);
        OcrDrawer.Visibility = Visibility.Collapsed;
        OcrColumn.Width = new GridLength(0);
    }

    private void OnCopyOcrTextClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(OcrTextBox.Text))
        {
            System.Windows.Clipboard.SetText(OcrTextBox.Text);
            StatusText.Text = "Copied extracted OCR text to clipboard.";
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        var bmp = EditorCanvas.ExportFlattened(BackdropCheck.IsChecked == true);
        FrameBitmapBridge.CopyToClipboard(bmp);
        StatusText.Text = "Copied annotated screenshot to clipboard!";
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        var bmp = EditorCanvas.ExportFlattened(BackdropCheck.IsChecked == true);
        _onPinRequested(bmp, $"Pin {_frame.Width}×{_frame.Height}");
        StatusText.Text = "Pinned screenshot above other windows.";
    }

    private void OnSaveAsClick(object sender, RoutedEventArgs e)
    {
        string defaultPath = _nextOutputPath("png");
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = System.IO.Path.GetFileName(defaultPath),
            InitialDirectory = System.IO.Path.GetDirectoryName(defaultPath),
            Filter = "PNG Image (*.png)|*.png|JPEG Image (*.jpg)|*.jpg"
        };
        if (dlg.ShowDialog(this) != true) return;

        var bmp = EditorCanvas.ExportFlattened(BackdropCheck.IsChecked == true);
        FrameBitmapBridge.SaveBitmap(bmp, dlg.FileName);
        _onSavedToFile?.Invoke(dlg.FileName);
        StatusText.Text = $"Saved to {System.IO.Path.GetFileName(dlg.FileName)}";
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => EditorCanvas.Undo();
    private void OnRedoClick(object sender, RoutedEventArgs e) => EditorCanvas.Redo();
    private void OnClearClick(object sender, RoutedEventArgs e) => EditorCanvas.ClearAll();

    private void UpdateUndoRedoButtons()
    {
        BtnUndo.IsEnabled = EditorCanvas.CanUndo;
        BtnRedo.IsEnabled = EditorCanvas.CanRedo;
    }

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        e.Handled = true;
        SetZoom(_zoom * (e.Delta > 0 ? 1.12 : 0.89));
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.18);
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => SetZoom(_zoom * 0.85);
    private void OnZoomFitClick(object sender, RoutedEventArgs e) => FitToViewport();

    private void FitToViewport()
    {
        double availW = Math.Max(300, CanvasScroller.ViewportWidth > 0 ? CanvasScroller.ViewportWidth - 88 : Width - 100);
        double availH = Math.Max(200, CanvasScroller.ViewportHeight > 0 ? CanvasScroller.ViewportHeight - 88 : Height - 200);
        double zx = availW / Math.Max(1, _frame.Width);
        double zy = availH / Math.Max(1, _frame.Height);
        SetZoom(Math.Min(1.0, Math.Min(zx, zy)));
    }

    private void SetZoom(double newZoom)
    {
        _zoom = Math.Clamp(newZoom, 0.2, 4.0);
        ZoomTransform.ScaleX = _zoom;
        ZoomTransform.ScaleY = _zoom;
        bool exact1To1 = Math.Abs(_zoom - 1.0) < 0.001;
        RenderOptions.SetBitmapScalingMode(EditorCanvas, exact1To1 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (e.Key == Key.Z) { EditorCanvas.Undo(); e.Handled = true; return; }
            if (e.Key == Key.Y) { EditorCanvas.Redo(); e.Handled = true; return; }
            if (e.Key == Key.C) { OnCopyClick(sender, e); e.Handled = true; return; }
            if (e.Key == Key.S) { OnSaveAsClick(sender, e); e.Handled = true; return; }
        }

        switch (e.Key)
        {
            case Key.Delete: EditorCanvas.DeleteSelected(); break;
            case Key.V: SelectTool(AnnotationTool.Select); break;
            case Key.A: SelectTool(AnnotationTool.Arrow); break;
            case Key.L: SelectTool(AnnotationTool.Line); break;
            case Key.R: SelectTool(AnnotationTool.Rectangle); break;
            case Key.E: SelectTool(AnnotationTool.Ellipse); break;
            case Key.P: SelectTool(AnnotationTool.Pen); break;
            case Key.H: SelectTool(AnnotationTool.Highlighter); break;
            case Key.N: SelectTool(AnnotationTool.StepBadge); break;
            case Key.T: SelectTool(AnnotationTool.Text); break;
            case Key.B: SelectTool(AnnotationTool.Blur); break;
            case Key.M: SelectTool(AnnotationTool.Pixelate); break;
            case Key.D: SelectTool(AnnotationTool.Redact); break;
        }
    }

    private void OnTitleDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) OnMaximizeClick(sender, e);
        else DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
