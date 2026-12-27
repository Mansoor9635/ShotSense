using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShotSense.App.Models;
using ShotSense.App.Rendering;
using ShotSense.Core.Capture;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;

namespace ShotSense.App.Windows;

public enum CaptureMode
{
    Region,
    Window,
    Ocr,
    ScrollRegion,
    RecordMp4,
    RecordGif
}

public sealed record CaptureOverlayResult(
    CaptureFrame Frame,
    BitmapSource FlattenedBitmap,
    Win32Native.RECT ScreenRect,
    IReadOnlyList<AnnotationItem> Annotations,
    string Action); // "Copy" | "Save" | "Pin" | "Ocr" | "Expand" | "Region"

public partial class CaptureOverlayWindow : Window
{
    private static readonly string[] PaletteHex = ["#38BDF8", "#F43F5E", "#10B981", "#F59E0B", "#A855F7", "#FFFFFF", "#0F172A"];

    private readonly CaptureFrame _virtualFrame;
    private readonly Win32Native.RECT _virtualBounds;
    private readonly IReadOnlyList<WindowTarget> _windows;
    private readonly CaptureMode _mode;
    private readonly bool _showFloatingToolbar;
    private readonly System.Windows.Media.Color _defaultColor;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    private bool _isWindowMode;
    private bool _isDragging;
    private bool _isFinalized;
    private System.Windows.Point _dragStartDip;
    private Rect _selectionDip = Rect.Empty;
    private WindowTarget? _hoveredWindow;
    private WriteableBitmap? _loupeBitmap;
    private AnnotationTool? _activeInlineTool;
    private Button? _activeToolButton;
    private SpringTracker? _toolbarXTracker;
    private SpringTracker? _toolbarYTracker;

    public CaptureOverlayResult? Result { get; private set; }

    public CaptureOverlayWindow(
        CaptureFrame virtualFrame,
        Win32Native.RECT virtualBounds,
        IReadOnlyList<WindowTarget> windows,
        CaptureMode mode,
        bool showFloatingToolbar = true,
        string defaultColorHex = "#38BDF8")
    {
        InitializeComponent();

        _virtualFrame = virtualFrame;
        _virtualBounds = virtualBounds;
        _windows = windows;
        _mode = mode;
        _showFloatingToolbar = showFloatingToolbar;
        _defaultColor = FrameBitmapBridge.ParseHexColor(defaultColorHex, System.Windows.Media.Color.FromRgb(56, 189, 248));
        _isWindowMode = mode == CaptureMode.Window;

        BackdropImage.Source = FrameBitmapBridge.ToBitmapSource(_virtualFrame);
        InlineCanvas.AttachInlineTextHost(InlineCanvasHost);
        InlineCanvas.StrokeColor = _defaultColor;
        InlineCanvas.StateChanged += () => BtnUndo.IsEnabled = InlineCanvas.CanUndo;

        BuildSwatches();
        AttachToolbarHoverSprings();

        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
        {
            _dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
            _dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
        }

        Left = _virtualBounds.Left / _dpiScaleX;
        Top = _virtualBounds.Top / _dpiScaleY;
        Width = _virtualBounds.Width / _dpiScaleX;
        Height = _virtualBounds.Height / _dpiScaleY;

        UpdateScrim(Rect.Empty);
        UpdateHintText();
        Activate();
        Focus();

        // Entrance pop for instruction pill
        SpringAnimator.Shared.SpringPopIn(HintPill, 0.88, -14, 0, SpringConfig.FloatingToolbar);
        BtnUndo.IsEnabled = false;
    }

    private void BuildSwatches()
    {
        SwatchPanel.Children.Clear();
        foreach (var hex in PaletteHex)
        {
            var col = FrameBitmapBridge.ParseHexColor(hex, Colors.Cyan);
            var btn = new Button
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(2.5, 0, 2.5, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = new SolidColorBrush(col),
                BorderBrush = col == _defaultColor ? System.Windows.Media.Brushes.White : new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105)),
                BorderThickness = new Thickness(col == _defaultColor ? 2.2 : 1),
                Tag = col
            };
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            template.VisualTree = border;
            btn.Template = template;
            btn.Click += (_, _) =>
            {
                InlineCanvas.StrokeColor = col;
                foreach (Button other in SwatchPanel.Children.OfType<Button>())
                {
                    bool active = Equals(other.Tag, col);
                    other.BorderBrush = active ? System.Windows.Media.Brushes.White : new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105));
                    other.BorderThickness = new Thickness(active ? 2.2 : 1);
                }
            };
            SpringAnimator.Shared.AttachHoverSpring(btn, 1.2);
            SwatchPanel.Children.Add(btn);
        }
    }

    private void AttachToolbarHoverSprings()
    {
        foreach (var child in ToolbarButtonsPanel.Children.OfType<Button>())
        {
            if (child != BtnCopy)
                SpringAnimator.Shared.AttachHoverSpring(child, 1.14);
            else
                SpringAnimator.Shared.AttachHoverSpring(child, 1.05);
        }
    }

    private void UpdateHintText()
    {
        HintText.Text = _mode switch
        {
            CaptureMode.Ocr => "OCR Snip: drag around text to extract offline  •  Click window to snap  •  Esc to cancel",
            CaptureMode.ScrollRegion => "Scroll Capture: select the scrollable area  •  Click window to snap  •  Esc to cancel",
            CaptureMode.RecordMp4 => "MP4 Recording: select recording region  •  Click window to snap  •  Esc to cancel",
            CaptureMode.RecordGif => "GIF Recording: select recording region  •  Click window to snap  •  Esc to cancel",
            _ => _isWindowMode
                ? "Window Capture: click highlighted window  •  Space for Region  •  Esc to cancel"
                : "Drag to select region  •  Click a window to snap  •  Space toggles mode  •  Esc to cancel"
        };
    }

    private void OnOverlayMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_isFinalized) return;

        var pos = e.GetPosition(RootGrid);
        _dragStartDip = pos;
        _isDragging = true;
        LoupeCard.Visibility = Visibility.Collapsed;
        WindowTagPill.Visibility = Visibility.Collapsed;
        RootGrid.CaptureMouse();
    }

    private void OnOverlayMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isFinalized) return;

        var pos = e.GetPosition(RootGrid);

        if (_isDragging)
        {
            double x = Math.Min(_dragStartDip.X, pos.X);
            double y = Math.Min(_dragStartDip.Y, pos.Y);
            double w = Math.Abs(pos.X - _dragStartDip.X);
            double h = Math.Abs(pos.Y - _dragStartDip.Y);

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                double side = Math.Max(w, h);
                w = side;
                h = side;
            }

            _selectionDip = new Rect(x, y, w, h);
            UpdateSelectionVisuals(_selectionDip);
            UpdateLoupe(pos);
            return;
        }

        // Hover window detection
        int screenX = _virtualBounds.Left + (int)Math.Round(pos.X * _dpiScaleX);
        int screenY = _virtualBounds.Top + (int)Math.Round(pos.Y * _dpiScaleY);
        var hit = WindowEnumerator.FindWindowAt(_windows, screenX, screenY);
        _hoveredWindow = hit;

        if (hit is not null)
        {
            var r = new Rect(
                (hit.Bounds.Left - _virtualBounds.Left) / _dpiScaleX,
                (hit.Bounds.Top - _virtualBounds.Top) / _dpiScaleY,
                hit.Bounds.Width / _dpiScaleX,
                hit.Bounds.Height / _dpiScaleY);
            UpdateSelectionVisuals(r, isWindowHover: true);
            WindowTagText.Text = string.IsNullOrEmpty(hit.ProcessName) ? hit.Title : $"{hit.ProcessName}  •  {Truncate(hit.Title, 44)}";
            WindowTagPill.Visibility = Visibility.Visible;
            WindowTagPill.Margin = new Thickness(
                Math.Clamp(r.Left + 8, 8, Math.Max(8, Width - 260)),
                Math.Max(8, r.Top - 30),
                0, 0);
        }
        else
        {
            UpdateScrim(Rect.Empty);
            SelectionBorder.Visibility = Visibility.Collapsed;
            DimPill.Visibility = Visibility.Collapsed;
            WindowTagPill.Visibility = Visibility.Collapsed;
        }

        UpdateLoupe(pos);
    }

    private void OnOverlayMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isFinalized || !_isDragging) return;
        _isDragging = false;
        RootGrid.ReleaseMouseCapture();

        var pos = e.GetPosition(RootGrid);
        double dragDist = (pos - _dragStartDip).Length;

        if (dragDist < 6 && _hoveredWindow is not null)
        {
            _selectionDip = new Rect(
                (_hoveredWindow.Bounds.Left - _virtualBounds.Left) / _dpiScaleX,
                (_hoveredWindow.Bounds.Top - _virtualBounds.Top) / _dpiScaleY,
                _hoveredWindow.Bounds.Width / _dpiScaleX,
                _hoveredWindow.Bounds.Height / _dpiScaleY);
        }
        else if (_selectionDip.IsEmpty || _selectionDip.Width < 12 || _selectionDip.Height < 12)
        {
            _selectionDip = Rect.Empty;
            UpdateScrim(Rect.Empty);
            SelectionBorder.Visibility = Visibility.Collapsed;
            DimPill.Visibility = Visibility.Collapsed;
            return;
        }

        FinalizeSelection();
    }

    private void OnOverlayRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_isFinalized)
        {
            // Exit active inline tool or cancel
            if (_activeInlineTool is not null)
            {
                ClearActiveTool();
                return;
            }
        }
        Result = null;
        DialogResult = false;
        Close();
    }

    private void FinalizeSelection()
    {
        var screenRect = DipToScreenRect(_selectionDip);
        if (screenRect.Width < 8 || screenRect.Height < 8) return;

        // Instant modes skip floating toolbar and return immediately
        if (_mode is CaptureMode.ScrollRegion or CaptureMode.RecordMp4 or CaptureMode.RecordGif)
        {
            var crop = _virtualFrame.Crop(
                screenRect.Left - _virtualBounds.Left,
                screenRect.Top - _virtualBounds.Top,
                screenRect.Width,
                screenRect.Height);
            Result = new CaptureOverlayResult(crop, FrameBitmapBridge.ToBitmapSource(crop), screenRect, [], "Region");
            DialogResult = true;
            Close();
            return;
        }

        if (_mode == CaptureMode.Ocr)
        {
            var crop = _virtualFrame.Crop(
                screenRect.Left - _virtualBounds.Left,
                screenRect.Top - _virtualBounds.Top,
                screenRect.Width,
                screenRect.Height);
            Result = new CaptureOverlayResult(crop, FrameBitmapBridge.ToBitmapSource(crop), screenRect, [], "Ocr");
            DialogResult = true;
            Close();
            return;
        }

        if (!_showFloatingToolbar)
        {
            var crop = _virtualFrame.Crop(
                screenRect.Left - _virtualBounds.Left,
                screenRect.Top - _virtualBounds.Top,
                screenRect.Width,
                screenRect.Height);
            Result = new CaptureOverlayResult(crop, FrameBitmapBridge.ToBitmapSource(crop), screenRect, [], "Copy");
            DialogResult = true;
            Close();
            return;
        }

        // Enter live post-capture mode with signature SPRING-ANIMATED floating editing toolbar!
        _isFinalized = true;
        LoupeCard.Visibility = Visibility.Collapsed;
        HintPill.Visibility = Visibility.Collapsed;
        WindowTagPill.Visibility = Visibility.Collapsed;
        UpdateSelectionVisuals(_selectionDip);

        // Keep InlineCanvas in EXACT native physical pixel dimensions so ClipToBounds never crops HiDPI selections!
        // Only the display RenderTransform maps native pixels onto the overlay DIP rect.
        var captured = _virtualFrame.Crop(
            screenRect.Left - _virtualBounds.Left,
            screenRect.Top - _virtualBounds.Top,
            screenRect.Width,
            screenRect.Height);
        InlineCanvas.SetBaseFrame(captured);
        InlineCanvas.Width = captured.Width;
        InlineCanvas.Height = captured.Height;
        RenderOptions.SetBitmapScalingMode(InlineCanvas, BitmapScalingMode.NearestNeighbor);
        InlineCanvas.RenderTransform = new ScaleTransform(
            _selectionDip.Width / Math.Max(1, captured.Width),
            _selectionDip.Height / Math.Max(1, captured.Height));
        InlineCanvas.IsHitTestVisible = false; // enabled as soon as a drawing tool is picked

        InlineCanvasHost.Margin = new Thickness(_selectionDip.Left, _selectionDip.Top, 0, 0);
        InlineCanvasHost.Width = _selectionDip.Width;
        InlineCanvasHost.Height = _selectionDip.Height;
        InlineCanvasHost.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        InlineCanvasHost.VerticalAlignment = System.Windows.VerticalAlignment.Top;
        InlineCanvasHost.Visibility = Visibility.Visible;

        ShowFloatingToolbarWithSpring(_selectionDip);
    }

    private void ShowFloatingToolbarWithSpring(Rect selDip)
    {
        FloatingToolbarHost.Visibility = Visibility.Visible;
        FloatingToolbarStack.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double barW = Math.Max(520, FloatingToolbarStack.DesiredSize.Width);
        double barH = 48;

        double targetX = Math.Clamp(selDip.Right - barW, 12, Math.Max(12, Width - barW - 12));
        double belowY = selDip.Bottom + 12;
        double aboveY = selDip.Top - barH - 14;
        double targetY = (belowY + barH + 16 <= Height)
            ? belowY
            : (aboveY >= 12 ? aboveY : Math.Clamp(selDip.Bottom - barH - 12, 12, Height - barH - 12));

        _toolbarXTracker = SpringAnimator.Shared.CreateTracker(targetX, x => Canvas.SetLeft(FloatingToolbarStack, x), SpringConfig.FloatingToolbar);
        _toolbarYTracker = SpringAnimator.Shared.CreateTracker(targetY, y => Canvas.SetTop(FloatingToolbarStack, y), SpringConfig.FloatingToolbar);

        // Signature entrance spring on the toolbar pill itself
        SpringAnimator.Shared.SpringPopIn(FloatingToolbarPill, fromScale: 0.72, offsetY: 26, delaySeconds: 0.0, config: SpringConfig.FloatingToolbar);

        // Cascading staggered spring pop on every icon button!
        int idx = 0;
        foreach (var btn in ToolbarButtonsPanel.Children.OfType<Button>())
        {
            double delay = Math.Min(0.24, idx * 0.015);
            var scale = SpringAnimator.EnsureScaleTransform(btn);
            var trans = SpringAnimator.EnsureTranslateTransform(btn);
            btn.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            SpringAnimator.Shared.Animate(0.55, 1.0, v => { scale.ScaleX = v; scale.ScaleY = v; }, SpringConfig.Bouncy, delay);
            SpringAnimator.Shared.Animate(12.0, 0.0, v => trans.Y = v, SpringConfig.FloatingToolbar, delay);
            idx++;
        }
    }

    private void OnToolClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag || !Enum.TryParse<AnnotationTool>(tag, out var tool))
            return;

        if (_activeInlineTool == tool)
        {
            ClearActiveTool();
            return;
        }

        _activeInlineTool = tool;
        if (_activeToolButton is not null)
        {
            _activeToolButton.Background = System.Windows.Media.Brushes.Transparent;
            _activeToolButton.BorderBrush = System.Windows.Media.Brushes.Transparent;
        }
        _activeToolButton = btn;
        btn.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(80, 56, 189, 248));
        btn.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248));

        InlineCanvas.SetTool(tool);
        InlineCanvas.IsHitTestVisible = true;
        InlineCanvas.Cursor = System.Windows.Input.Cursors.Cross;

        bool isEffect = tool is AnnotationTool.Blur or AnnotationTool.Pixelate;
        bool showSub = tool != AnnotationTool.Redact;
        if (showSub)
        {
            SwatchPanel.Visibility = isEffect ? Visibility.Collapsed : Visibility.Visible;
            SubSliderLabel.Text = isEffect ? (tool == AnnotationTool.Blur ? "Blur" : "Mosaic") : "Size";
            SubSlider.Minimum = isEffect ? 6 : 2;
            SubSlider.Maximum = isEffect ? 40 : 18;
            SubSlider.Value = isEffect ? InlineCanvas.EffectIntensity : InlineCanvas.Thickness;

            if (SubToolbarPill.Visibility != Visibility.Visible)
            {
                SubToolbarPill.Visibility = Visibility.Visible;
                SpringAnimator.Shared.SpringPopIn(SubToolbarPill, fromScale: 0.85, offsetY: -8, config: SpringConfig.Snappy);
            }
        }
        else
        {
            SubToolbarPill.Visibility = Visibility.Collapsed;
        }
    }

    private void ClearActiveTool()
    {
        _activeInlineTool = null;
        if (_activeToolButton is not null)
        {
            _activeToolButton.Background = System.Windows.Media.Brushes.Transparent;
            _activeToolButton.BorderBrush = System.Windows.Media.Brushes.Transparent;
            _activeToolButton = null;
        }
        InlineCanvas.CommitInlineText();
        InlineCanvas.IsHitTestVisible = false;
        SubToolbarPill.Visibility = Visibility.Collapsed;
    }

    private void OnSubSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (InlineCanvas is null) return;
        if (_activeInlineTool is AnnotationTool.Blur or AnnotationTool.Pixelate)
            InlineCanvas.EffectIntensity = e.NewValue;
        else
            InlineCanvas.Thickness = e.NewValue;
    }

    private void OnUndoClick(object sender, RoutedEventArgs e) => InlineCanvas.Undo();
    private void OnOcrClick(object sender, RoutedEventArgs e) => CompleteWithAction("Ocr");
    private void OnPinClick(object sender, RoutedEventArgs e) => CompleteWithAction("Pin");
    private void OnExpandClick(object sender, RoutedEventArgs e) => CompleteWithAction("Expand");
    private void OnSaveClick(object sender, RoutedEventArgs e) => CompleteWithAction("Save");
    private void OnCopyClick(object sender, RoutedEventArgs e) => CompleteWithAction("Copy");

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
        Close();
    }

    private void CompleteWithAction(string action)
    {
        if (InlineCanvas.BaseFrame is null) return;
        InlineCanvas.CommitInlineText();
        var screenRect = DipToScreenRect(_selectionDip);
        var flattened = InlineCanvas.ExportFlattened(addBackdropFrame: false);
        Result = new CaptureOverlayResult(
            InlineCanvas.BaseFrame,
            flattened,
            screenRect,
            InlineCanvas.GetAnnotationsSnapshot(),
            action);
        DialogResult = true;
        Close();
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_isFinalized && _activeInlineTool is not null)
            {
                ClearActiveTool();
                return;
            }
            Result = null;
            DialogResult = false;
            Close();
            return;
        }

        if (!_isFinalized)
        {
            if (e.Key == Key.Space)
            {
                _isWindowMode = !_isWindowMode;
                UpdateHintText();
                return;
            }

            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && !_selectionDip.IsEmpty)
            {
                double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                double dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                double dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                _selectionDip.Offset(dx, dy);
                UpdateSelectionVisuals(_selectionDip);
            }
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            if (e.Key == Key.Z) { InlineCanvas.Undo(); e.Handled = true; return; }
            if (e.Key == Key.Y) { InlineCanvas.Redo(); e.Handled = true; return; }
            if (e.Key == Key.C) { CompleteWithAction("Copy"); e.Handled = true; return; }
            if (e.Key == Key.S) { CompleteWithAction("Save"); e.Handled = true; return; }
        }

        if (e.Key == Key.Enter) { CompleteWithAction("Copy"); return; }

        // Single-key tool shortcuts once toolbar is open
        switch (e.Key)
        {
            case Key.A: OnToolClick(BtnToolArrow, e); break;
            case Key.R: OnToolClick(BtnToolRect, e); break;
            case Key.E: OnToolClick(BtnToolEllipse, e); break;
            case Key.P: OnToolClick(BtnToolPen, e); break;
            case Key.H: OnToolClick(BtnToolHighlighter, e); break;
            case Key.N: OnToolClick(BtnToolStep, e); break;
            case Key.T: OnToolClick(BtnToolText, e); break;
            case Key.B: OnToolClick(BtnToolBlur, e); break;
            case Key.M: OnToolClick(BtnToolPixelate, e); break;
            case Key.D: OnToolClick(BtnToolRedact, e); break;
        }
    }

    private void UpdateSelectionVisuals(Rect rect, bool isWindowHover = false)
    {
        UpdateScrim(rect);
        SelectionBorder.Visibility = Visibility.Visible;
        SelectionBorder.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        SelectionBorder.VerticalAlignment = System.Windows.VerticalAlignment.Top;
        SelectionBorder.Margin = new Thickness(rect.Left, rect.Top, 0, 0);
        SelectionBorder.Width = Math.Max(0, rect.Width);
        SelectionBorder.Height = Math.Max(0, rect.Height);
        SelectionBorder.BorderBrush = new SolidColorBrush(
            isWindowHover ? System.Windows.Media.Color.FromRgb(99, 102, 241) : System.Windows.Media.Color.FromRgb(56, 189, 248));
        SelectionBorder.BorderThickness = new Thickness(isWindowHover ? 2.5 : 1.8);

        var pxRect = DipToScreenRect(rect);
        DimText.Text = $"{pxRect.Width} × {pxRect.Height} px";
        DimPill.Visibility = Visibility.Visible;
        double dimY = rect.Top >= 30 ? rect.Top - 26 : rect.Bottom + 6;
        DimPill.Margin = new Thickness(Math.Clamp(rect.Left, 6, Math.Max(6, Width - 120)), Math.Clamp(dimY, 6, Math.Max(6, Height - 30)), 0, 0);
    }

    private void UpdateScrim(Rect cutout)
    {
        var full = new RectangleGeometry(new Rect(0, 0, Math.Max(1, Width), Math.Max(1, Height)));
        if (cutout.IsEmpty || cutout.Width < 1 || cutout.Height < 1)
        {
            ScrimPath.Data = full;
            return;
        }

        var hole = new RectangleGeometry(cutout);
        ScrimPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, hole);
    }

    private void UpdateLoupe(System.Windows.Point dipPos)
    {
        const int radius = 7; // 15x15 pixel sample patch
        const int patch = radius * 2 + 1;
        _loupeBitmap ??= new WriteableBitmap(patch, patch, 96, 96, PixelFormats.Bgra32, null);

        int cx = Math.Clamp((int)Math.Round(dipPos.X * _dpiScaleX), 0, _virtualFrame.Width - 1);
        int cy = Math.Clamp((int)Math.Round(dipPos.Y * _dpiScaleY), 0, _virtualFrame.Height - 1);

        byte[] buf = new byte[patch * patch * 4];
        for (int dy = -radius; dy <= radius; dy++)
        {
            int sy = Math.Clamp(cy + dy, 0, _virtualFrame.Height - 1);
            for (int dx = -radius; dx <= radius; dx++)
            {
                int sx = Math.Clamp(cx + dx, 0, _virtualFrame.Width - 1);
                var p = _virtualFrame.GetPixel(sx, sy);
                int idx = ((dy + radius) * patch + (dx + radius)) * 4;
                buf[idx] = p.B; buf[idx + 1] = p.G; buf[idx + 2] = p.R; buf[idx + 3] = 255;
            }
        }

        _loupeBitmap.WritePixels(new Int32Rect(0, 0, patch, patch), buf, patch * 4, 0);
        LoupeImage.Source = _loupeBitmap;

        var center = _virtualFrame.GetPixel(cx, cy);
        string hex = $"#{center.R:X2}{center.G:X2}{center.B:X2}";
        LoupeHexText.Text = hex;
        LoupeSwatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(center.R, center.G, center.B));
        LoupeCoordText.Text = $"{_virtualBounds.Left + cx}, {_virtualBounds.Top + cy}";

        double lx = dipPos.X + 22;
        double ly = dipPos.Y + 22;
        if (lx + 130 > Width) lx = dipPos.X - 140;
        if (ly + 165 > Height) ly = dipPos.Y - 170;
        LoupeCard.Margin = new Thickness(lx, ly, 0, 0);
        LoupeCard.Visibility = Visibility.Visible;
    }

    private Win32Native.RECT DipToScreenRect(Rect dip)
    {
        // Floor start and ceiling end so every physical pixel inside the selection border is preserved verbatim
        int x0 = Math.Clamp((int)Math.Floor(dip.Left * _dpiScaleX), 0, _virtualFrame.Width - 1);
        int y0 = Math.Clamp((int)Math.Floor(dip.Top * _dpiScaleY), 0, _virtualFrame.Height - 1);
        int x1 = Math.Clamp((int)Math.Ceiling(dip.Right * _dpiScaleX), x0 + 1, _virtualFrame.Width);
        int y1 = Math.Clamp((int)Math.Ceiling(dip.Bottom * _dpiScaleY), y0 + 1, _virtualFrame.Height);
        return new Win32Native.RECT
        {
            Left = _virtualBounds.Left + x0,
            Top = _virtualBounds.Top + y0,
            Right = _virtualBounds.Left + x1,
            Bottom = _virtualBounds.Top + y1
        };
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";
}
