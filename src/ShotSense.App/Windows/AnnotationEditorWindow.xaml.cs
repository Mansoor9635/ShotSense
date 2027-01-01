using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShotSense.App.Models;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Ocr;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public partial class AnnotationEditorWindow : Window
{
    private string[] GetSwatches()
    {
        string accent = ThemeService.ActivePalette.Accent;
        string defStroke = _settings.DefaultAnnotationColor;
        var list = new List<string> { accent, defStroke, "#F43F5E", "#22C55E", "#F59E0B", "#FFFFFF", "#0F172A" };
        return list.Distinct(StringComparer.OrdinalIgnoreCase).Take(7).ToArray();
    }

    private readonly AppSettings _settings;
    private readonly Action<BitmapSource, string> _onPinRequested;
    private readonly Action<string>? _onSavedToFile;
    private readonly Action<string>? _onOpenExternalFile;
    private readonly Func<string, string> _nextOutputPath;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _confirmIconTimer;

    private string _activeDock = "Draw";
    private AnnotationTool _activeDrawTool = AnnotationTool.Arrow;
    private AnnotationTool _activeRedactTool = AnnotationTool.Redact; // Blackout recommended default!
    private Rect? _pendingCropRect;
    private System.Windows.Point _measureStart;
    private double _zoom = 1.0;
    private int _editVersion;
    private int _savedEditVersion;
    private OcrExtractionResult? _lastOcr;

    public AnnotationEditorWindow(
        CaptureFrame frame,
        IReadOnlyList<AnnotationItem>? initialAnnotations,
        AppSettings settings,
        Func<string, string> nextOutputPath,
        Action<BitmapSource, string> onPinRequested,
        Action<string>? onSavedToFile = null,
        Action<string>? onOpenExternalFile = null)
    {
        InitializeComponent();

        _settings = settings;
        _nextOutputPath = nextOutputPath;
        _onPinRequested = onPinRequested;
        _onSavedToFile = onSavedToFile;
        _onOpenExternalFile = onOpenExternalFile;

        EditorCanvas.SetBaseFrame(frame, clearHistory: true);
        EditorCanvas.AttachInlineTextHost(CanvasHost);
        EditorCanvas.StrokeColor = FrameBitmapBridge.ParseHexColor(settings.DefaultAnnotationColor, System.Windows.Media.Color.FromRgb(20, 184, 166));
        EditorCanvas.EffectIntensity = Math.Clamp(settings.DefaultBlurRadius, 8, 42);
        _activeRedactTool = settings.DefaultBlurMode.ToUpperInvariant() switch
        {
            "GAUSSIAN" or "BLUR" => AnnotationTool.Blur,
            "PIXELATE" => AnnotationTool.Pixelate,
            _ => AnnotationTool.Redact
        };
        CanvasHost.Width = frame.Width;
        CanvasHost.Height = frame.Height;
        UpdateMetaLabel();

        if (initialAnnotations is { Count: > 0 })
            EditorCanvas.LoadAnnotations(initialAnnotations);

        EditorCanvas.ContentEdited += () => _editVersion++;
        EditorCanvas.StateChanged += () =>
        {
            UpdateUndoRedoButtons();
            UpdateMetaLabel();
        };
        EditorCanvas.CropRequested += rect =>
        {
            _pendingCropRect = rect;
            Canvas.SetLeft(PendingCropRectVisual, Math.Floor(rect.X));
            Canvas.SetTop(PendingCropRectVisual, Math.Floor(rect.Y));
            PendingCropRectVisual.Width = Math.Max(1, Math.Ceiling(rect.Right) - Math.Floor(rect.X));
            PendingCropRectVisual.Height = Math.Max(1, Math.Ceiling(rect.Bottom) - Math.Floor(rect.Y));
            PendingCropRectVisual.Visibility = Visibility.Visible;
            CropDimsText.Text = $"{PendingCropRectVisual.Width:0} × {PendingCropRectVisual.Height:0} px";
            CropConfirmBar.Visibility = Visibility.Visible;
            StatusText.Text = "Press Enter or click Apply crop — Esc cancels.";
        };
        EditorCanvas.OcrTextClicked += word =>
        {
            ShowToast(FrameBitmapBridge.TryCopyText(word) ? $"Copied \"{word}\"" : "Clipboard busy — try again");
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ConfirmToast.Visibility = Visibility.Collapsed;
        };

        _confirmIconTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _confirmIconTimer.Tick += (_, _) =>
        {
            _confirmIconTimer.Stop();
            SaveGlyph.Text = (string)FindResource("Glyph.Save");
            SaveBtnLabel.Text = "Save";
            CopyGlyph.Text = (string)FindResource("Glyph.Copy");
            CopyBtnLabel.Text = "Copy";
        };

        UpdateUndoRedoButtons();
        SetDockMode("Draw");

        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.Mica, _settings, excludeFromCapture: true);
            FitToViewport();
            SpringAnimator.Shared.SpringPopIn(ToolDock, 0.88, 12, 0, SpringConfig.FloatingToolbar);
        };
    }

    private void UpdateMetaLabel()
    {
        if (EditorCanvas.BaseFrame is not { } f) return;
        bool hasAlpha = false;
        for (int i = 3; i < f.Pixels.Length; i += 4)
        {
            if (f.Pixels[i] < 255) { hasAlpha = true; break; }
        }
        string alphaTag = hasAlpha ? "RGBA alpha" : "RGB opaque";
        var profile = _settings.ActiveImageProfile;
        ImageMetaText.Text = $"{f.Width} × {f.Height} px  ·  {alphaTag}  ·  {profile.ShortLabel}";
        if (ExportInfoText is not null)
        {
            ExportInfoText.Text = profile.IsLossless
                ? $"{profile.Format.ToUpperInvariant()} is lossless (exact pixels). JPEG is lossy (default q={_settings.JpegQuality}). Blackout redactions are permanently flattened into every export including the clipboard."
                : $"Active format: JPEG q={profile.JpegQuality} (lossy — may soften text edges). PNG/TIFF/BMP are lossless. Blackout redactions are permanently flattened into every export.";
        }
    }

    private void OnDockClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
            SetDockMode(tag);
    }

    private void SetDockMode(string mode)
    {
        _activeDock = mode;
        var accentTint = (System.Windows.Media.Brush)FindResource("Brush.AccentTint");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var normal = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        foreach (var btn in DockPanel.Children.OfType<Button>())
        {
            bool active = string.Equals(btn.Tag as string, mode, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? accentTint : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = active ? accent : normal;
            if (btn.Content is TextBlock tb)
            {
                tb.Foreground = active ? accent : normal;
                tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
            }
        }

        if (mode != "OCR")
            EditorCanvas.SetOcrOverlay(_lastOcr, false);
        if (mode != "Crop")
            ClearPendingCrop();
        StudioMeasureCanvas.Width = CanvasHost.Width;
        StudioMeasureCanvas.Height = CanvasHost.Height;
        StudioMeasureCanvas.Visibility = mode == "Measure" ? Visibility.Visible : Visibility.Collapsed;
        EditorCanvas.IsHitTestVisible = mode != "Measure";

        InspectorTitle.Text = mode;
        InspectorContent.Children.Clear();

        switch (mode)
        {
            case "Select":
                EditorCanvas.SetTool(AnnotationTool.Select);
                AddHint("Click any annotation to select or drag it. Press Delete to remove.");
                break;

            case "Crop":
                EditorCanvas.SetTool(AnnotationTool.Crop);
                AddHint("Drag a rectangle on the canvas, then confirm with Apply crop (Enter) or Cancel (Esc).");
                break;

            case "Draw":
                EditorCanvas.SetTool(_activeDrawTool);
                AddOptionGrid(new (string Label, AnnotationTool Tool)[]
                {
                    ("Arrow", AnnotationTool.Arrow),
                    ("Line", AnnotationTool.Line),
                    ("Rectangle", AnnotationTool.Rectangle),
                    ("Ellipse", AnnotationTool.Ellipse),
                    ("Pen", AnnotationTool.Pen),
                    ("Highlight", AnnotationTool.Highlighter),
                    ("Step 1·2", AnnotationTool.StepBadge)
                }, isDraw: true);
                AddLabel("Colour");
                AddColorSwatches();
                AddLabel("Stroke width");
                AddSlider(2, 18, EditorCanvas.Thickness, v => EditorCanvas.Thickness = v);
                AddLabel($"Opacity ({Math.Round(EditorCanvas.AnnotationOpacity * 100)}%)");
                AddSlider(0.2, 1.0, EditorCanvas.AnnotationOpacity, v => EditorCanvas.AnnotationOpacity = v);
                if (_activeDrawTool is AnnotationTool.Rectangle or AnnotationTool.Ellipse)
                {
                    var fillChk = new CheckBox
                    {
                        Content = "Fill shape tint",
                        Style = (Style)FindResource("ToggleSwitch"),
                        IsChecked = EditorCanvas.ShapeFilled,
                        FontSize = 12,
                        Margin = new Thickness(0, 0, 0, 10)
                    };
                    fillChk.Checked += (_, _) => EditorCanvas.ShapeFilled = true;
                    fillChk.Unchecked += (_, _) => EditorCanvas.ShapeFilled = false;
                    InspectorContent.Children.Add(fillChk);
                }
                break;

            case "Text":
                EditorCanvas.SetTool(AnnotationTool.Text);
                AddLabel("Colour");
                AddColorSwatches();
                AddLabel("Font size");
                AddSlider(12, 48, EditorCanvas.FontSize, v => EditorCanvas.FontSize = v);
                AddLabel($"Opacity ({Math.Round(EditorCanvas.AnnotationOpacity * 100)}%)");
                AddSlider(0.25, 1.0, EditorCanvas.AnnotationOpacity, v => EditorCanvas.AnnotationOpacity = v);
                var boldChk = new CheckBox
                {
                    Content = "Bold weight",
                    Style = (Style)FindResource("ToggleSwitch"),
                    IsChecked = EditorCanvas.TextBold,
                    FontSize = 12,
                    Margin = new Thickness(0, 0, 0, 10)
                };
                boldChk.Checked += (_, _) => EditorCanvas.TextBold = true;
                boldChk.Unchecked += (_, _) => EditorCanvas.TextBold = false;
                InspectorContent.Children.Add(boldChk);
                AddHint("Click anywhere on the image to type inline. Press Enter to commit.");
                break;

            case "Measure":
                StudioMeasureLine.Visibility = Visibility.Collapsed;
                StudioMeasureBadge.Visibility = Visibility.Collapsed;
                AddHint("Drag anywhere across the image to measure Euclidean distance, Δx × Δy, and angle in exact image pixels.");
                break;

            case "Redact":
                EditorCanvas.SetTool(_activeRedactTool);
                AddRedactCard("Blackout", "Recommended for secrets", AnnotationTool.Redact, isRecommended: true);
                AddRedactCard("Blur", "Visual softening only", AnnotationTool.Blur, isRecommended: false);
                AddRedactCard("Pixelate", "Mosaic block average", AnnotationTool.Pixelate, isRecommended: false);
                if (_activeRedactTool is AnnotationTool.Blur or AnnotationTool.Pixelate)
                {
                    AddLabel(_activeRedactTool == AnnotationTool.Blur ? "Blur strength" : "Block size");
                    AddSlider(6, 42, EditorCanvas.EffectIntensity, v => EditorCanvas.EffectIntensity = v);
                }
                AddHint("Tip: Always prefer Blackout for passwords, API tokens, and personal data. Redactions are permanently flattened into every export.");
                break;

            case "OCR":
                _ = RunOcrInspectorAsync();
                break;
        }
    }

    private async Task RunOcrInspectorAsync()
    {
        AddHint("Scanning flattened image offline with Windows OCR...");
        try
        {
            var flat = EditorCanvas.ExportFlattened(addBackdropFrame: false);
            var ocrFrame = FrameBitmapBridge.FromBitmapSource(flat);
            _lastOcr = await OcrService.RecognizeAsync(ocrFrame, _settings.PreferredOcrLanguage, _settings.ActiveOcrProfile.Mode);
            EditorCanvas.SetOcrOverlay(_lastOcr, true);

            InspectorContent.Children.Clear();
            if (string.IsNullOrWhiteSpace(_lastOcr.FullText))
            {
                AddHint("No readable text detected.\nTry cropping closer to the text or zooming in before extracting.");
                return;
            }

            int words = _lastOcr.Lines.Sum(l => l.Words.Count);
            AddLabel($"{words} words · {_lastOcr.LanguageTag}");
            var tb = new TextBox
            {
                Text = _lastOcr.FullText,
                Style = (Style)FindResource("StudioTextBox"),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = 200,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 11.5
            };
            InspectorContent.Children.Add(tb);

            var copyBtn = new Button
            {
                Content = "Copy all text",
                Style = (Style)FindResource("PrimaryButton"),
                Margin = new Thickness(0, 10, 0, 0)
            };
            copyBtn.Click += (_, _) =>
            {
                ShowToast(FrameBitmapBridge.TryCopyText(tb.Text) ? "Copied OCR text" : "Clipboard busy — try again");
            };
            InspectorContent.Children.Add(copyBtn);
            AddHint("Click any highlighted word directly on the canvas to copy it.");
        }
        catch (Exception ex)
        {
            InspectorContent.Children.Clear();
            AddHint($"OCR error: {ex.Message}");
        }
    }

    private void AddRedactCard(string title, string subtitle, AnnotationTool tool, bool isRecommended)
    {
        bool active = _activeRedactTool == tool;
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = System.Windows.Input.Cursors.Hand,
            Background = active ? (System.Windows.Media.Brush)FindResource("Brush.AccentTint") : (System.Windows.Media.Brush)FindResource("Brush.InputBg"),
            BorderBrush = active ? (System.Windows.Media.Brush)FindResource("Brush.Accent") : (System.Windows.Media.Brush)FindResource("Brush.Border"),
            BorderThickness = new Thickness(1)
        };
        var sp = new StackPanel();
        var row = new Grid();
        row.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary")
        });
        if (isRecommended)
        {
            row.Children.Add(new TextBlock
            {
                Text = "Recommended",
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("Brush.Accent"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        sp.Children.Add(row);
        sp.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextSecondary"),
            Margin = new Thickness(0, 2, 0, 0)
        });
        card.Child = sp;
        card.MouseLeftButtonDown += (_, _) =>
        {
            _activeRedactTool = tool;
            EditorCanvas.SetTool(tool);
            SetDockMode("Redact");
        };
        InspectorContent.Children.Add(card);
    }

    private void AddOptionGrid((string Label, AnnotationTool Tool)[] items, bool isDraw)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (label, tool) in items)
        {
            bool active = isDraw && _activeDrawTool == tool;
            var btn = new Button
            {
                Content = label,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 5, 10, 5),
                Style = (Style)FindResource("GhostButton"),
                Background = active ? (System.Windows.Media.Brush)FindResource("Brush.AccentTint") : (System.Windows.Media.Brush)FindResource("Brush.InputBg"),
                BorderBrush = active ? (System.Windows.Media.Brush)FindResource("Brush.Accent") : (System.Windows.Media.Brush)FindResource("Brush.Border"),
                Foreground = active ? (System.Windows.Media.Brush)FindResource("Brush.Accent") : (System.Windows.Media.Brush)FindResource("Brush.TextPrimary")
            };
            btn.Click += (_, _) =>
            {
                if (isDraw) _activeDrawTool = tool;
                EditorCanvas.SetTool(tool);
                SetDockMode("Draw");
            };
            wrap.Children.Add(btn);
        }
        InspectorContent.Children.Add(wrap);
    }

    private void AddColorSwatches()
    {
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        foreach (string hex in GetSwatches())
        {
            var col = FrameBitmapBridge.ParseHexColor(hex, Colors.DodgerBlue);
            bool active = col == EditorCanvas.StrokeColor;
            var btn = new Button
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = new SolidColorBrush(col),
                BorderBrush = active ? System.Windows.Media.Brushes.White : (System.Windows.Media.Brush)FindResource("Brush.BorderStrong"),
                BorderThickness = new Thickness(active ? 2.5 : 1)
            };
            var tmpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            tmpl.VisualTree = bd;
            btn.Template = tmpl;
            btn.Click += (_, _) =>
            {
                EditorCanvas.StrokeColor = col;
                SetDockMode(_activeDock);
            };
            row.Children.Add(btn);
        }
        InspectorContent.Children.Add(row);
    }

    private void AddSlider(double min, double max, double current, Action<double> onChanged)
    {
        var slider = new Slider { Minimum = min, Maximum = max, Value = current, Margin = new Thickness(0, 0, 0, 12) };
        slider.ValueChanged += (_, e) => onChanged(e.NewValue);
        InspectorContent.Children.Add(slider);
    }

    private void AddLabel(string text)
    {
        InspectorContent.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextSecondary"),
            Margin = new Thickness(0, 0, 0, 6)
        });
    }

    private void AddHint(string text)
    {
        InspectorContent.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
            Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextMuted"),
            Margin = new Thickness(0, 6, 0, 0)
        });
    }

    private void ShowToast(string message)
    {
        ConfirmToastText.Text = message;
        ConfirmToast.Visibility = Visibility.Visible;
        SpringAnimator.Shared.SpringPopIn(ConfirmToast, 0.9, -8, 0, SpringConfig.Snappy);
        StatusText.Text = message;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnBackdropToggle(object sender, RoutedEventArgs e)
    {
        bool framed = BackdropCheck.IsChecked == true;
        if (framed)
        {
            StudioBackdropBorder.Padding = new Thickness(32);
            StudioBackdropBorder.CornerRadius = new CornerRadius(14);
            StudioBackdropBorder.Background = new LinearGradientBrush(
                System.Windows.Media.Color.FromRgb(22, 27, 36),
                System.Windows.Media.Color.FromRgb(34, 41, 56),
                new System.Windows.Point(0, 0),
                new System.Windows.Point(1, 1));
            ImageClipBorder.CornerRadius = new CornerRadius(10);
        }
        else
        {
            StudioBackdropBorder.Padding = new Thickness(0);
            StudioBackdropBorder.CornerRadius = new CornerRadius(0);
            StudioBackdropBorder.Background = System.Windows.Media.Brushes.Transparent;
            ImageClipBorder.CornerRadius = new CornerRadius(0);
        }
    }

    private void ClearPendingCrop()
    {
        _pendingCropRect = null;
        PendingCropRectVisual.Visibility = Visibility.Collapsed;
        CropConfirmBar.Visibility = Visibility.Collapsed;
    }

    private void OnConfirmCropClick(object sender, RoutedEventArgs e)
    {
        if (_pendingCropRect is not { } rect) return;
        ClearPendingCrop();
        EditorCanvas.ApplyCrop(rect);
        if (EditorCanvas.BaseFrame is { } f)
        {
            CanvasHost.Width = f.Width;
            CanvasHost.Height = f.Height;
            StudioMeasureCanvas.Width = f.Width;
            StudioMeasureCanvas.Height = f.Height;
        }
        ShowToast("Cropped at native resolution");
        FitToViewport();
    }

    private void OnCancelCropClick(object sender, RoutedEventArgs e)
    {
        ClearPendingCrop();
        StatusText.Text = "Crop cancelled.";
    }

    private void OnStudioMeasureDown(object sender, MouseButtonEventArgs e)
    {
        _measureStart = e.GetPosition(StudioMeasureCanvas);
        StudioMeasureLine.X1 = _measureStart.X;
        StudioMeasureLine.Y1 = _measureStart.Y;
        StudioMeasureLine.X2 = _measureStart.X;
        StudioMeasureLine.Y2 = _measureStart.Y;
        StudioMeasureLine.Visibility = Visibility.Visible;
        StudioMeasureBadge.Visibility = Visibility.Visible;
        StudioMeasureCanvas.CaptureMouse();
    }

    private void OnStudioMeasureMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!StudioMeasureCanvas.IsMouseCaptured) return;
        var p = e.GetPosition(StudioMeasureCanvas);
        StudioMeasureLine.X2 = p.X;
        StudioMeasureLine.Y2 = p.Y;
        double dx = Math.Abs(p.X - _measureStart.X);
        double dy = Math.Abs(p.Y - _measureStart.Y);
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double deg = Math.Atan2(p.Y - _measureStart.Y, p.X - _measureStart.X) * (180.0 / Math.PI);
        StudioMeasureText.Text = $"{dist:F1} px  ({dx:F0}×{dy:F0})  {deg:F0}°";
        Canvas.SetLeft(StudioMeasureBadge, Math.Clamp((_measureStart.X + p.X) / 2 + 10, 4, Math.Max(4, StudioMeasureCanvas.Width - 165)));
        Canvas.SetTop(StudioMeasureBadge, Math.Clamp((_measureStart.Y + p.Y) / 2 - 26, 4, Math.Max(4, StudioMeasureCanvas.Height - 28)));
        StatusText.Text = $"Measured {StudioMeasureText.Text} (image pixels)";
    }

    private void OnStudioMeasureUp(object sender, MouseButtonEventArgs e)
    {
        StudioMeasureCanvas.ReleaseMouseCapture();
        if (!string.IsNullOrEmpty(StudioMeasureText.Text))
            ShowToast(FrameBitmapBridge.TryCopyText(StudioMeasureText.Text) ? $"Copied {StudioMeasureText.Text}" : "Clipboard busy — try again");
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        var bmp = EditorCanvas.ExportFlattened(BackdropCheck.IsChecked == true);
        if (!FrameBitmapBridge.TryCopyToClipboard(bmp, out string? err))
        {
            ShotSenseDialog.Show(this, "Clipboard unavailable", err ?? "Another app is holding the clipboard. Try again.", ShotSenseDialogTone.Warning);
            return;
        }
        _savedEditVersion = _editVersion;
        UpdateUndoRedoButtons();
        CopyGlyph.Text = (string)FindResource("Glyph.Check");
        CopyBtnLabel.Text = "Copied";
        _confirmIconTimer.Stop();
        _confirmIconTimer.Start();
        ShowToast("Copied lossless PNG to clipboard");
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        var bmp = EditorCanvas.ExportFlattened(BackdropCheck.IsChecked == true);
        _onPinRequested(bmp, $"Pin {bmp.PixelWidth}×{bmp.PixelHeight}");
        _savedEditVersion = _editVersion;
        UpdateUndoRedoButtons();
        ShowToast("Pinned above windows");
    }

    private void OnSaveAsClick(object sender, RoutedEventArgs e)
    {
        var profile = _settings.ActiveImageProfile;
        string defaultPath = _nextOutputPath(profile.Extension);
        int filterIndex = profile.Format.ToUpperInvariant() switch
        {
            "TIFF" => 2,
            "BMP" => 3,
            "JPEG" => 4,
            _ => 1
        };
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            FileName = System.IO.Path.GetFileName(defaultPath),
            InitialDirectory = System.IO.Path.GetDirectoryName(defaultPath),
            FilterIndex = filterIndex,
            Filter = $"PNG Image - Lossless (*.png)|*.png|TIFF Image - Uncompressed Lossless (*.tif)|*.tif|BMP Image - Uncompressed Lossless (*.bmp)|*.bmp|JPEG Image - Lossy q={_settings.JpegQuality} (*.jpg)|*.jpg"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var bmp = EditorCanvas.ExportFlattened(BackdropCheck.IsChecked == true);
            FrameBitmapBridge.SaveBitmap(bmp, dlg.FileName, _settings.JpegQuality);
            _savedEditVersion = _editVersion;
            UpdateUndoRedoButtons();
            SaveGlyph.Text = (string)FindResource("Glyph.Check");
            SaveBtnLabel.Text = "Saved";
            _confirmIconTimer.Stop();
            _confirmIconTimer.Start();
            _onSavedToFile?.Invoke(dlg.FileName);
            ShowToast($"Saved {System.IO.Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            ShotSense.Core.Diagnostics.AppLogger.Error("Studio", $"Save failed for {dlg.FileName}", ex);
            ShotSenseDialog.Show(this, "Could not save file", ex.Message, ShotSenseDialogTone.Error);
        }
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => EditorCanvas.Undo();
    private void OnRedoClick(object sender, RoutedEventArgs e) => EditorCanvas.Redo();
    private void OnClearClick(object sender, RoutedEventArgs e) => EditorCanvas.ClearAll();

    private void UpdateUndoRedoButtons()
    {
        BtnUndo.IsEnabled = EditorCanvas.CanUndo;
        BtnRedo.IsEnabled = EditorCanvas.CanRedo;
        if (UnsavedDot is not null)
            UnsavedDot.Visibility = (_editVersion != _savedEditVersion) && EditorCanvas.IsDirty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCanvasMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        e.Handled = true;
        SetZoom(_zoom * (e.Delta > 0 ? 1.12 : 0.89));
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.18);
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => SetZoom(_zoom * 0.85);
    private void OnZoomActualClick(object sender, RoutedEventArgs e) => SetZoom(1.0);
    private void OnZoomFitClick(object sender, RoutedEventArgs e) => FitToViewport();

    private void FitToViewport()
    {
        if (EditorCanvas.BaseFrame is not { } f) return;
        double availW = Math.Max(300, CanvasScroller.ViewportWidth > 0 ? CanvasScroller.ViewportWidth - 64 : Width - 340);
        double availH = Math.Max(200, CanvasScroller.ViewportHeight > 0 ? CanvasScroller.ViewportHeight - 100 : Height - 200);
        SetZoom(Math.Min(1.0, Math.Min(availW / Math.Max(1, f.Width), availH / Math.Max(1, f.Height))));
    }

    private void SetZoom(double newZoom)
    {
        _zoom = Math.Clamp(newZoom, 0.2, 6.0);
        ZoomTransform.ScaleX = _zoom;
        ZoomTransform.ScaleY = _zoom;
        // Pixel-inspection sharpness at exact 100% AND >= 200% zoom!
        bool crispPixels = Math.Abs(_zoom - 1.0) < 0.001 || _zoom >= 2.0;
        RenderOptions.SetBitmapScalingMode(EditorCanvas, crispPixels ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_editVersion != _savedEditVersion && EditorCanvas.IsDirty)
        {
            var choice = ShotSenseDialog.Show(
                this,
                "Unsaved edits",
                "You have unexported edits in ShotSense Studio. Would you like to copy the flattened image before closing?",
                ShotSenseDialogTone.Question,
                primaryLabel: "Copy & Close",
                secondaryLabel: "Discard",
                cancelLabel: "Cancel");
            if (choice == ShotSenseDialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (choice == ShotSenseDialogResult.Primary)
                OnCopyClick(this, new RoutedEventArgs());
        }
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
            if (e.Key == Key.O)
            {
                e.Handled = true;
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Open Image in ShotSense Studio",
                    Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico;*.gif"
                };
                if (dlg.ShowDialog(this) == true)
                    _onOpenExternalFile?.Invoke(dlg.FileName);
                return;
            }
        }

        if (_pendingCropRect is not null)
        {
            if (e.Key == Key.Enter) { OnConfirmCropClick(sender, e); e.Handled = true; return; }
            if (e.Key == Key.Escape) { OnCancelCropClick(sender, e); e.Handled = true; return; }
        }

        switch (e.Key)
        {
            case Key.Delete: EditorCanvas.DeleteSelected(); break;
            case Key.V: SetDockMode("Select"); break;
            case Key.C: SetDockMode("Crop"); break;
            case Key.A: _activeDrawTool = AnnotationTool.Arrow; SetDockMode("Draw"); break;
            case Key.L: _activeDrawTool = AnnotationTool.Line; SetDockMode("Draw"); break;
            case Key.R: _activeDrawTool = AnnotationTool.Rectangle; SetDockMode("Draw"); break;
            case Key.E: _activeDrawTool = AnnotationTool.Ellipse; SetDockMode("Draw"); break;
            case Key.P: _activeDrawTool = AnnotationTool.Pen; SetDockMode("Draw"); break;
            case Key.H: _activeDrawTool = AnnotationTool.Highlighter; SetDockMode("Draw"); break;
            case Key.N: _activeDrawTool = AnnotationTool.StepBadge; SetDockMode("Draw"); break;
            case Key.T: SetDockMode("Text"); break;
            case Key.D: _activeRedactTool = AnnotationTool.Redact; SetDockMode("Redact"); break;
            case Key.B: _activeRedactTool = AnnotationTool.Blur; SetDockMode("Redact"); break;
            case Key.M: _activeRedactTool = AnnotationTool.Pixelate; SetDockMode("Redact"); break;
            case Key.U: SetDockMode("Measure"); break;
            case Key.O: SetDockMode("OCR"); break;
        }
    }

    private void OnEditorDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void OnEditorDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
            e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
        {
            foreach (var f in files)
                _onOpenExternalFile?.Invoke(f);
        }
    }

    private void OnTitleDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) OnMaximizeClick(sender, e);
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    internal void TestSetDockMode(string mode) => SetDockMode(mode);
    internal void TestMarkExported()
    {
        _savedEditVersion = _editVersion;
        UpdateUndoRedoButtons();
    }
    internal bool TestIsUnsavedDotVisible => UnsavedDot.Visibility == Visibility.Visible;
    internal bool TestIsDirtyForClose => _editVersion != _savedEditVersion && EditorCanvas.IsDirty;
    internal void TestTriggerCrop(Rect rect)
    {
        _pendingCropRect = rect;
        System.Windows.Controls.Canvas.SetLeft(PendingCropRectVisual, Math.Floor(rect.X));
        System.Windows.Controls.Canvas.SetTop(PendingCropRectVisual, Math.Floor(rect.Y));
        PendingCropRectVisual.Width = Math.Max(1, Math.Ceiling(rect.Right) - Math.Floor(rect.X));
        PendingCropRectVisual.Height = Math.Max(1, Math.Ceiling(rect.Bottom) - Math.Floor(rect.Y));
        PendingCropRectVisual.Visibility = Visibility.Visible;
        CropDimsText.Text = $"{PendingCropRectVisual.Width:0} × {PendingCropRectVisual.Height:0} px";
        CropConfirmBar.Visibility = Visibility.Visible;
    }
    internal void TestCancelCrop() => OnCancelCropClick(this, new RoutedEventArgs());
    internal void TestConfirmCrop() => OnConfirmCropClick(this, new RoutedEventArgs());
    internal string TestCropDimsText => CropDimsText.Text;
    internal bool TestCropBarVisible => CropConfirmBar.Visibility == Visibility.Visible;
    internal AnnotationCanvasControl TestCanvas => EditorCanvas;
}
