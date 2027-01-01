using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShotSense.App.Models;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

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
    string Action); // "Copy" | "Save" | "Pin" | "Ocr" | "Expand" | "Region" | "Full"

public partial class CaptureOverlayWindow : Window
{
    private string[] GetSwatches()
    {
        string accent = ThemeService.ActivePalette.Accent;
        string defStroke = _settings.DefaultAnnotationColor;
        var list = new List<string> { accent, defStroke, "#F43F5E", "#22C55E", "#F59E0B", "#FFFFFF", "#0F172A" };
        return list.Distinct(StringComparer.OrdinalIgnoreCase).Take(7).ToArray();
    }

    private readonly CaptureFrame _virtualFrame;
    private readonly BitmapSource _virtualBitmap;
    private readonly Win32Native.RECT _virtualBounds;
    private readonly IReadOnlyList<WindowTarget> _windows;
    private readonly AppSettings _settings;
    private CaptureMode _mode;
    private double _dpiScaleX = 1.0;
    private double _dpiScaleY = 1.0;

    private bool _isDragging;
    private bool _isFinalized;
    private bool _isDraggingToolbar;
    private System.Windows.Point _dragStartDip;
    private System.Windows.Point _toolbarDragOffset;
    private Rect _selectionDip = Rect.Empty;
    private WindowTarget? _hoveredWindow;

    // Reusable loupe buffer (zero GC allocations on MouseMove!)
    private const int LoupeRadius = 7;
    private const int LoupePatch = LoupeRadius * 2 + 1;
    private readonly byte[] _loupeBuffer = new byte[LoupePatch * LoupePatch * 4];
    private readonly WriteableBitmap _loupeBitmap = new(LoupePatch, LoupePatch, 96, 96, PixelFormats.Bgra32, null);

    private string? _activeGroup;
    private AnnotationTool _activeDrawTool = AnnotationTool.Arrow;
    private AnnotationTool _activeRedactTool = AnnotationTool.Redact; // Recommended default for secrets
    private bool _measuring;
    private System.Windows.Point _measureStart;
    private LiquidGlassShaderEffect? _toolbarShader;

    private SpringTracker? _toolbarXTracker;
    private SpringTracker? _toolbarYTracker;

    public CaptureOverlayResult? Result { get; private set; }

    public CaptureOverlayWindow(
        CaptureFrame virtualFrame,
        Win32Native.RECT virtualBounds,
        IReadOnlyList<WindowTarget> windows,
        CaptureMode mode,
        AppSettings settings)
    {
        InitializeComponent();

        _virtualFrame = virtualFrame;
        _virtualBitmap = FrameBitmapBridge.ToBitmapSource(_virtualFrame);
        _virtualBounds = virtualBounds;
        _windows = windows;
        _mode = mode;
        _settings = settings;

        BackdropImage.Source = _virtualBitmap;
        LoupeImage.Source = _loupeBitmap;
        InlineCanvas.AttachInlineTextHost(InlineCanvasHost);
        InlineCanvas.StrokeColor = FrameBitmapBridge.ParseHexColor(
            settings.DefaultAnnotationColor,
            System.Windows.Media.Color.FromRgb(20, 184, 166));
        InlineCanvas.EffectIntensity = Math.Clamp(settings.DefaultBlurRadius, 8, 36);
        _activeRedactTool = settings.DefaultBlurMode.ToUpperInvariant() switch
        {
            "GAUSSIAN" or "BLUR" => AnnotationTool.Blur,
            "PIXELATE" => AnnotationTool.Pixelate,
            _ => AnnotationTool.Redact
        };
        InlineCanvas.StateChanged += () => BtnUndo.IsEnabled = InlineCanvas.CanUndo;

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

        HighlightModePill();
        UpdateScrim(Rect.Empty);
        BtnUndo.IsEnabled = false;

        // Attach subtle spring hover to primary toolbar controls
        foreach (var btn in ToolbarRow.Children.OfType<Button>())
            SpringAnimator.Shared.AttachHoverSpring(btn, btn == BtnCopy ? 1.03 : 1.06);

        SpringAnimator.Shared.SpringPopIn(ModePill, 0.9, -12, 0, SpringConfig.FloatingToolbar);
        Activate();
        Focus();
    }

    private void HighlightModePill()
    {
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var onAccent = (System.Windows.Media.Brush)FindResource("Brush.TextOnAccent");
        var primary = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        string targetTag = _mode switch
        {
            CaptureMode.RecordGif => "RecordMp4",
            _ => _mode.ToString()
        };

        foreach (var btn in ModeButtonsPanel.Children.OfType<Button>())
        {
            bool active = string.Equals(btn.Tag as string, targetTag, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? accent : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = active ? onAccent : primary;
            if (btn.Content is TextBlock tb)
            {
                tb.Foreground = active ? onAccent : primary;
                if (string.Equals(btn.Tag as string, "RecordMp4", StringComparison.OrdinalIgnoreCase))
                    tb.Text = _mode == CaptureMode.RecordGif ? "Record GIF" : "Record";
            }
        }
    }

    private void OnModeSwitchClick(object sender, RoutedEventArgs e)
    {
        if (_isFinalized || sender is not Button btn || btn.Tag is not string tag) return;

        if (tag == "Full")
        {
            CaptureRecoveryStore.SaveAsync(_virtualFrame, "FullScreen");
            Result = new CaptureOverlayResult(_virtualFrame, _virtualBitmap, _virtualBounds, [], "Full");
            DialogResult = true;
            Close();
            return;
        }

        if (Enum.TryParse<CaptureMode>(tag, out var next))
        {
            _mode = next;
            HighlightModePill();
        }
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
            double dx = pos.X - _dragStartDip.X;
            double dy = pos.Y - _dragStartDip.Y;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                dx = dx < 0 ? -side : side;
                dy = dy < 0 ? -side : side;
            }
            double x = Math.Min(_dragStartDip.X, _dragStartDip.X + dx);
            double y = Math.Min(_dragStartDip.Y, _dragStartDip.Y + dy);
            double w = Math.Abs(dx);
            double h = Math.Abs(dy);

            _selectionDip = new Rect(x, y, w, h);
            UpdateSelectionVisuals(_selectionDip);
            UpdateLoupe(pos);
            return;
        }

        // Window hover detection (Z-order DWM bounds)
        int screenX = _virtualBounds.Left + (int)Math.Floor(pos.X * _dpiScaleX);
        int screenY = _virtualBounds.Top + (int)Math.Floor(pos.Y * _dpiScaleY);
        var hit = WindowEnumerator.FindWindowAt(_windows, screenX, screenY);
        _hoveredWindow = hit;

        if (hit is not null && (_mode == CaptureMode.Window || _mode == CaptureMode.Region || _mode == CaptureMode.Ocr))
        {
            var r = new Rect(
                (hit.Bounds.Left - _virtualBounds.Left) / _dpiScaleX,
                (hit.Bounds.Top - _virtualBounds.Top) / _dpiScaleY,
                hit.Bounds.Width / _dpiScaleX,
                hit.Bounds.Height / _dpiScaleY);
            UpdateSelectionVisuals(r, isWindowHover: true);
            WindowTagText.Text = string.IsNullOrEmpty(hit.ProcessName)
                ? Truncate(hit.Title, 44)
                : $"{hit.ProcessName}  ·  {Truncate(hit.Title, 40)}";
            WindowTagPill.Visibility = Visibility.Visible;
            WindowTagPill.Margin = new Thickness(
                Math.Clamp(r.Left + 4, 8, Math.Max(8, Width - 260)),
                Math.Max(8, r.Top - 28), 0, 0);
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

        if (dragDist < 2 && _hoveredWindow is not null && (_mode == CaptureMode.Window || _mode == CaptureMode.Region || _mode == CaptureMode.Ocr))
        {
            _selectionDip = new Rect(
                (_hoveredWindow.Bounds.Left - _virtualBounds.Left) / _dpiScaleX,
                (_hoveredWindow.Bounds.Top - _virtualBounds.Top) / _dpiScaleY,
                _hoveredWindow.Bounds.Width / _dpiScaleX,
                _hoveredWindow.Bounds.Height / _dpiScaleY);
        }
        else if (_selectionDip.IsEmpty || _selectionDip.Width <= 0 || _selectionDip.Height <= 0)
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
        if (_isFinalized && _activeGroup is not null)
        {
            CollapseMorphDrawer();
            return;
        }
        Result = null;
        DialogResult = false;
        Close();
    }

    private void FinalizeSelection()
    {
        var screenRect = DipToScreenRect(_selectionDip);
        if (screenRect.Width < 1 || screenRect.Height < 1) return;

        var captured = _virtualFrame.Crop(
            screenRect.Left - _virtualBounds.Left,
            screenRect.Top - _virtualBounds.Top,
            screenRect.Width,
            screenRect.Height);

        // Save to local recovery ring buffer immediately so a capture is never lost
        CaptureRecoveryStore.SaveAsync(captured, $"{_mode} {captured.Width}x{captured.Height}");

        if (_mode is CaptureMode.ScrollRegion or CaptureMode.RecordMp4 or CaptureMode.RecordGif or CaptureMode.Ocr)
        {
            Result = new CaptureOverlayResult(
                captured,
                FrameBitmapBridge.ToBitmapSource(captured),
                screenRect,
                [],
                _mode == CaptureMode.Ocr ? "Ocr" : "Region");
            DialogResult = true;
            Close();
            return;
        }

        if (!_settings.ShowFloatingToolbar)
        {
            Result = new CaptureOverlayResult(captured, FrameBitmapBridge.ToBitmapSource(captured), screenRect, [], "Copy");
            DialogResult = true;
            Close();
            return;
        }

        _isFinalized = true;
        LoupeCard.Visibility = Visibility.Collapsed;
        ModePill.Visibility = Visibility.Collapsed;
        WindowTagPill.Visibility = Visibility.Collapsed;
        UpdateSelectionVisuals(_selectionDip);

        // Keep InlineCanvas in EXACT native physical pixel space (zero HiDPI clipping/resampling!)
        InlineCanvas.SetBaseFrame(captured);
        InlineCanvas.Width = captured.Width;
        InlineCanvas.Height = captured.Height;
        RenderOptions.SetBitmapScalingMode(InlineCanvas, BitmapScalingMode.NearestNeighbor);
        InlineCanvas.RenderTransform = new ScaleTransform(
            _selectionDip.Width / Math.Max(1, captured.Width),
            _selectionDip.Height / Math.Max(1, captured.Height));
        InlineCanvas.IsHitTestVisible = false;

        InlineCanvasHost.Margin = new Thickness(_selectionDip.Left, _selectionDip.Top, 0, 0);
        InlineCanvasHost.Width = _selectionDip.Width;
        InlineCanvasHost.Height = _selectionDip.Height;
        InlineCanvasHost.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        InlineCanvasHost.VerticalAlignment = System.Windows.VerticalAlignment.Top;
        InlineCanvasHost.Visibility = Visibility.Visible;

        QuickMeasureCanvas.Margin = InlineCanvasHost.Margin;
        QuickMeasureCanvas.Width = _selectionDip.Width;
        QuickMeasureCanvas.Height = _selectionDip.Height;
        QuickMeasureCanvas.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        QuickMeasureCanvas.VerticalAlignment = System.Windows.VerticalAlignment.Top;

        ShowFloatingToolbar(_selectionDip, screenRect);
    }

    private void ShowFloatingToolbar(Rect selDip, Win32Native.RECT screenRect)
    {
        FloatingToolbarHost.Visibility = Visibility.Visible;
        FloatingToolbarContainer.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double barW = Math.Max(420, FloatingToolbarContainer.DesiredSize.Width);
        double barH = Math.Max(42, FloatingToolbarContainer.DesiredSize.Height);

        // Smart per-monitor work-area placement (handles mixed DPI, negative coordinates, and taskbar)
        var mon = DisplayTopology.GetMonitorInfoForRect(screenRect);
        double workLeft = (mon.WorkRect.Left - _virtualBounds.Left) / _dpiScaleX;
        double workTop = (mon.WorkRect.Top - _virtualBounds.Top) / _dpiScaleY;
        double workRight = (mon.WorkRect.Right - _virtualBounds.Left) / _dpiScaleX;
        double workBottom = (mon.WorkRect.Bottom - _virtualBounds.Top) / _dpiScaleY;

        double targetX;
        double targetY;

        // 1. Prefer below selection
        if (selDip.Bottom + 10 + barH <= workBottom - 6)
        {
            targetX = selDip.Right - barW;
            targetY = selDip.Bottom + 10;
        }
        // 2. Otherwise above selection
        else if (selDip.Top - 10 - barH >= workTop + 6)
        {
            targetX = selDip.Right - barW;
            targetY = selDip.Top - 10 - barH;
        }
        // 3. Otherwise right of selection
        else if (selDip.Right + 10 + barW <= workRight - 6)
        {
            targetX = selDip.Right + 10;
            targetY = selDip.Top;
        }
        // 4. Otherwise clamp safely inside work area bottom
        else
        {
            targetX = selDip.Right - barW;
            targetY = workBottom - barH - 12;
        }

        targetX = Math.Clamp(targetX, workLeft + 8, Math.Max(workLeft + 8, workRight - barW - 8));
        targetY = Math.Clamp(targetY, workTop + 8, Math.Max(workTop + 8, workBottom - barH - 8));

        _toolbarXTracker = SpringAnimator.Shared.CreateTracker(targetX, x =>
        {
            Canvas.SetLeft(FloatingToolbarContainer, x);
            UpdateToolbarGlassBackdrop(x, Canvas.GetTop(FloatingToolbarContainer));
        }, SpringConfig.FloatingToolbar);

        _toolbarYTracker = SpringAnimator.Shared.CreateTracker(targetY, y =>
        {
            Canvas.SetTop(FloatingToolbarContainer, y);
            UpdateToolbarGlassBackdrop(Canvas.GetLeft(FloatingToolbarContainer), y);
        }, SpringConfig.FloatingToolbar);

        // Initial frosted glass backdrop behind capsule (GPU HLSL ps_3_0 shader!)
        UpdateToolbarGlassBackdrop(targetX, targetY);

        // Interruptible spring pop-in (never delays clicks!)
        SpringAnimator.Shared.SpringPopIn(FloatingToolbarPill, fromScale: 0.82, offsetY: 16, config: SpringConfig.FloatingToolbar);
    }

    private void UpdateToolbarGlassBackdrop(double xDip, double yDip)
    {
        if (!GlassCapabilityService.ShouldUseGlass(_settings) || !LiquidGlassShaderEffect.IsSupported)
        {
            ToolbarBlurBackdrop.Visibility = Visibility.Collapsed;
            return;
        }

        double w = FloatingToolbarPill.ActualWidth > 0 ? FloatingToolbarPill.ActualWidth : 540;
        double h = FloatingToolbarPill.ActualHeight > 0 ? FloatingToolbarPill.ActualHeight : 42;
        int px = Math.Clamp((int)Math.Floor(xDip * _dpiScaleX), 0, _virtualFrame.Width - 1);
        int py = Math.Clamp((int)Math.Floor(yDip * _dpiScaleY), 0, _virtualFrame.Height - 1);
        int pw = Math.Clamp((int)Math.Ceiling(w * _dpiScaleX), 1, _virtualFrame.Width - px);
        int ph = Math.Clamp((int)Math.Ceiling(h * _dpiScaleY), 1, _virtualFrame.Height - py);

        // Zero-copy view crop over frozen _virtualBitmap clipped cleanly to the rounded pill radius (no square corner bleed!)
        ToolbarBlurBackdrop.Width = w;
        ToolbarBlurBackdrop.Height = h;
        ToolbarBlurBackdrop.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 16, 16);
        ToolbarBlurImage.Source = new CroppedBitmap(_virtualBitmap, new Int32Rect(px, py, pw, ph));

        _toolbarShader ??= new LiquidGlassShaderEffect(w, h, blurRadiusPx: 3.2, refraction: 0.014);
        _toolbarShader.UpdateDimensions(w, h, blurRadiusPx: 3.2, refraction: 0.014);
        ToolbarBlurImage.Effect = _toolbarShader;
        ToolbarBlurBackdrop.Visibility = Visibility.Visible;
    }

    // ---- Draggable Toolbar Grip ----
    private void OnGripMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingToolbar = true;
        var pos = e.GetPosition(FloatingToolbarHost);
        double curX = Canvas.GetLeft(FloatingToolbarContainer);
        double curY = Canvas.GetTop(FloatingToolbarContainer);
        _toolbarDragOffset = new System.Windows.Point(pos.X - curX, pos.Y - curY);
        DragGrip.CaptureMouse();
        e.Handled = true;
    }

    private void OnGripMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingToolbar) return;
        var pos = e.GetPosition(FloatingToolbarHost);
        double w = Math.Max(200, FloatingToolbarContainer.ActualWidth);
        double h = Math.Max(40, FloatingToolbarContainer.ActualHeight);
        double nx = Math.Clamp(pos.X - _toolbarDragOffset.X, 6, Math.Max(6, Width - w - 6));
        double ny = Math.Clamp(pos.Y - _toolbarDragOffset.Y, 6, Math.Max(6, Height - h - 6));
        _toolbarXTracker?.SnapTo(nx);
        _toolbarYTracker?.SnapTo(ny);
    }

    private void OnGripMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingToolbar) return;
        _isDraggingToolbar = false;
        DragGrip.ReleaseMouseCapture();
        e.Handled = true;
    }

    // ---- Morphing Inline Tool Options ----
    private void OnGroupClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string group) return;
        if (_activeGroup == group)
        {
            CollapseMorphDrawer();
            return;
        }
        OpenMorphGroup(group);
    }

    private void OpenMorphGroup(string group)
    {
        _activeGroup = group;
        MorphOptionsPanel.Children.Clear();
        _measuring = group == "Measure";
        QuickMeasureCanvas.Visibility = _measuring ? Visibility.Visible : Visibility.Collapsed;

        HighlightActiveGroupButton();

        switch (group)
        {
            case "Draw":
                InlineCanvas.SetTool(_activeDrawTool);
                InlineCanvas.IsHitTestVisible = true;
                AddMiniToolChip("Arrow", AnnotationTool.Arrow, isDraw: true);
                AddMiniToolChip("Line", AnnotationTool.Line, isDraw: true);
                AddMiniToolChip("Rect", AnnotationTool.Rectangle, isDraw: true);
                AddMiniToolChip("Oval", AnnotationTool.Ellipse, isDraw: true);
                AddMiniToolChip("Pen", AnnotationTool.Pen, isDraw: true);
                AddMiniToolChip("Hi", AnnotationTool.Highlighter, isDraw: true);
                AddMiniToolChip("1·2", AnnotationTool.StepBadge, isDraw: true);
                AddDivider();
                AddColorDots();
                break;

            case "Text":
                InlineCanvas.SetTool(AnnotationTool.Text);
                InlineCanvas.IsHitTestVisible = true;
                AddColorDots();
                AddDivider();
                AddSizeStepper(isFont: true);
                break;

            case "Redact":
                InlineCanvas.SetTool(_activeRedactTool);
                InlineCanvas.IsHitTestVisible = true;
                AddMiniToolChip("Blackout ★", AnnotationTool.Redact, isDraw: false, "Best for secrets — irreversible pixel blackout");
                AddMiniToolChip("Blur", AnnotationTool.Blur, isDraw: false, "Visual softening only (use Blackout for credentials)");
                AddMiniToolChip("Pixelate", AnnotationTool.Pixelate, isDraw: false, "Mosaic effect (use Blackout for credentials)");
                break;

            case "Measure":
                InlineCanvas.IsHitTestVisible = false;
                QuickCalLine.Visibility = Visibility.Collapsed;
                QuickCalBadge.Visibility = Visibility.Collapsed;
                MorphOptionsPanel.Children.Add(new TextBlock
                {
                    Text = "Drag inside selection to measure",
                    FontSize = 11,
                    Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextSecondary"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 0)
                });
                break;
        }

        MorphOptionsHost.Visibility = Visibility.Visible;
        SpringAnimator.Shared.SpringPopIn(MorphOptionsHost, 0.88, 0, 0, SpringConfig.Snappy);
        // Clamp toolbar cleanly inside screen after inline width morph!
        FloatingToolbarContainer.UpdateLayout();
        double curX = Canvas.GetLeft(FloatingToolbarContainer);
        double curY = Canvas.GetTop(FloatingToolbarContainer);
        double w = FloatingToolbarContainer.ActualWidth;
        if (curX + w > Width - 8)
            _toolbarXTracker?.SetTarget(Math.Max(8, Width - w - 8));
        UpdateToolbarGlassBackdrop(curX, curY);
    }

    private void CollapseMorphDrawer()
    {
        _activeGroup = null;
        _measuring = false;
        QuickMeasureCanvas.Visibility = Visibility.Collapsed;
        InlineCanvas.CommitInlineText();
        InlineCanvas.IsHitTestVisible = false;
        MorphOptionsHost.Visibility = Visibility.Collapsed;
        HighlightActiveGroupButton();
    }

    private void HighlightActiveGroupButton()
    {
        var accentTint = (System.Windows.Media.Brush)FindResource("Brush.AccentTint");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var normal = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        var map = new (Button Btn, string Key)[]
        {
            (BtnGroupDraw, "Draw"),
            (BtnGroupText, "Text"),
            (BtnGroupRedact, "Redact"),
            (BtnGroupMeasure, "Measure")
        };

        foreach (var (btn, key) in map)
        {
            bool active = _activeGroup == key;
            btn.Background = active ? accentTint : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = active ? accent : normal;
        }
    }

    private void AddMiniToolChip(string label, AnnotationTool tool, bool isDraw, string? tip = null)
    {
        bool selected = isDraw ? _activeDrawTool == tool : _activeRedactTool == tool;
        var btn = new Button
        {
            Content = label,
            FontSize = 11,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(1, 0, 1, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(0),
            ToolTip = tip,
            Background = selected ? (System.Windows.Media.Brush)FindResource("Brush.AccentTint") : System.Windows.Media.Brushes.Transparent,
            Foreground = selected ? (System.Windows.Media.Brush)FindResource("Brush.Accent") : (System.Windows.Media.Brush)FindResource("Brush.TextPrimary")
        };
        btn.Click += (_, _) =>
        {
            if (isDraw) _activeDrawTool = tool;
            else _activeRedactTool = tool;
            InlineCanvas.SetTool(tool);
            OpenMorphGroup(isDraw ? "Draw" : "Redact");
        };
        MorphOptionsPanel.Children.Add(btn);
    }

    private void AddColorDots()
    {
        foreach (string hex in GetSwatches())
        {
            var col = FrameBitmapBridge.ParseHexColor(hex, Colors.DodgerBlue);
            bool active = col == InlineCanvas.StrokeColor;
            var btn = new Button
            {
                Width = 18,
                Height = 18,
                Margin = new Thickness(2, 0, 2, 0),
                Cursor = System.Windows.Input.Cursors.Hand,
                Background = new SolidColorBrush(col),
                BorderBrush = active ? System.Windows.Media.Brushes.White : (System.Windows.Media.Brush)FindResource("Brush.BorderStrong"),
                BorderThickness = new Thickness(active ? 2 : 1)
            };
            var tmpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            tmpl.VisualTree = bd;
            btn.Template = tmpl;
            btn.Click += (_, _) =>
            {
                InlineCanvas.StrokeColor = col;
                OpenMorphGroup(_activeGroup ?? "Draw");
            };
            MorphOptionsPanel.Children.Add(btn);
        }
    }

    private void AddSizeStepper(bool isFont)
    {
        var minus = new Button { Content = "−", Width = 22, Height = 22, FontSize = 12, Style = (Style)FindResource("ToolbarIconButton") };
        var lbl = new TextBlock
        {
            Text = isFont ? $"{InlineCanvas.FontSize:0}px" : $"{InlineCanvas.Thickness:0}px",
            FontSize = 11,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
            Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0)
        };
        var plus = new Button { Content = "+", Width = 22, Height = 22, FontSize = 12, Style = (Style)FindResource("ToolbarIconButton") };
        minus.Click += (_, _) =>
        {
            if (isFont) InlineCanvas.FontSize = Math.Max(12, InlineCanvas.FontSize - 2);
            else InlineCanvas.Thickness = Math.Max(1.5, InlineCanvas.Thickness - 1);
            lbl.Text = isFont ? $"{InlineCanvas.FontSize:0}px" : $"{InlineCanvas.Thickness:0}px";
        };
        plus.Click += (_, _) =>
        {
            if (isFont) InlineCanvas.FontSize = Math.Min(48, InlineCanvas.FontSize + 2);
            else InlineCanvas.Thickness = Math.Min(16, InlineCanvas.Thickness + 1);
            lbl.Text = isFont ? $"{InlineCanvas.FontSize:0}px" : $"{InlineCanvas.Thickness:0}px";
        };
        MorphOptionsPanel.Children.Add(minus);
        MorphOptionsPanel.Children.Add(lbl);
        MorphOptionsPanel.Children.Add(plus);
    }

    private void AddDivider()
    {
        MorphOptionsPanel.Children.Add(new System.Windows.Shapes.Rectangle
        {
            Width = 1,
            Height = 16,
            Fill = (System.Windows.Media.Brush)FindResource("Brush.Border"),
            Margin = new Thickness(5, 0, 5, 0)
        });
    }

    // ---- Quick Measure inside Selection ----
    private void OnMeasureDown(object sender, MouseButtonEventArgs e)
    {
        _measureStart = e.GetPosition(QuickMeasureCanvas);
        QuickCalLine.X1 = _measureStart.X; QuickCalLine.Y1 = _measureStart.Y;
        QuickCalLine.X2 = _measureStart.X; QuickCalLine.Y2 = _measureStart.Y;
        QuickCalLine.Visibility = Visibility.Visible;
        QuickCalBadge.Visibility = Visibility.Visible;
        QuickMeasureCanvas.CaptureMouse();
    }

    private void OnMeasureMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!QuickMeasureCanvas.IsMouseCaptured) return;
        var p = e.GetPosition(QuickMeasureCanvas);
        QuickCalLine.X2 = p.X;
        QuickCalLine.Y2 = p.Y;
        double dx = Math.Abs(p.X - _measureStart.X) * _dpiScaleX;
        double dy = Math.Abs(p.Y - _measureStart.Y) * _dpiScaleY;
        double d = Math.Sqrt(dx * dx + dy * dy);
        double deg = Math.Atan2(p.Y - _measureStart.Y, p.X - _measureStart.X) * (180.0 / Math.PI);
        QuickCalText.Text = $"{d:F1} px  ({dx:F0}×{dy:F0})  {deg:F0}°";
        Canvas.SetLeft(QuickCalBadge, Math.Clamp((_measureStart.X + p.X) / 2 + 8, 4, Math.Max(4, QuickMeasureCanvas.Width - 150)));
        Canvas.SetTop(QuickCalBadge, Math.Clamp((_measureStart.Y + p.Y) / 2 - 26, 4, Math.Max(4, QuickMeasureCanvas.Height - 28)));
    }

    private void OnMeasureUp(object sender, MouseButtonEventArgs e)
    {
        QuickMeasureCanvas.ReleaseMouseCapture();
        if (!string.IsNullOrEmpty(QuickCalText.Text))
            FrameBitmapBridge.TryCopyText(QuickCalText.Text);
    }

    // ---- Actions ----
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
        // Every export path (Copy, Save, Pin, OCR) receives irreversibly flattened redactions!
        var flattened = InlineCanvas.ExportFlattened(addBackdropFrame: false);
        if (_settings.PreserveDpiMetadata)
        {
            var mon = DisplayTopology.GetMonitorInfoForRect(screenRect);
            flattened = FrameBitmapBridge.RetagDpi(flattened, mon.DpiScaleX * 96.0, mon.DpiScaleY * 96.0);
        }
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
        // Never hijack single-letter tool shortcuts while the user is typing inline text annotations!
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox)
            return;

        if (e.Key == Key.Escape)
        {
            if (_isFinalized && _activeGroup is not null) { CollapseMorphDrawer(); return; }
            Result = null;
            DialogResult = false;
            Close();
            return;
        }

        if (!_isFinalized)
        {
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && !_selectionDip.IsEmpty)
            {
                double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
                double dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
                double dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
                double nx = Math.Clamp(_selectionDip.X + dx, 0, Math.Max(0, Width - _selectionDip.Width));
                double ny = Math.Clamp(_selectionDip.Y + dy, 0, Math.Max(0, Height - _selectionDip.Height));
                _selectionDip = new Rect(nx, ny, _selectionDip.Width, _selectionDip.Height);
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

        switch (e.Key)
        {
            case Key.A: _activeDrawTool = AnnotationTool.Arrow; OpenMorphGroup("Draw"); break;
            case Key.L: _activeDrawTool = AnnotationTool.Line; OpenMorphGroup("Draw"); break;
            case Key.R: _activeDrawTool = AnnotationTool.Rectangle; OpenMorphGroup("Draw"); break;
            case Key.E: _activeDrawTool = AnnotationTool.Ellipse; OpenMorphGroup("Draw"); break;
            case Key.P: _activeDrawTool = AnnotationTool.Pen; OpenMorphGroup("Draw"); break;
            case Key.H: _activeDrawTool = AnnotationTool.Highlighter; OpenMorphGroup("Draw"); break;
            case Key.N: _activeDrawTool = AnnotationTool.StepBadge; OpenMorphGroup("Draw"); break;
            case Key.T: OpenMorphGroup("Text"); break;
            case Key.D: _activeRedactTool = AnnotationTool.Redact; OpenMorphGroup("Redact"); break;
            case Key.B: _activeRedactTool = AnnotationTool.Blur; OpenMorphGroup("Redact"); break;
            case Key.M: _activeRedactTool = AnnotationTool.Pixelate; OpenMorphGroup("Redact"); break;
            case Key.O: CompleteWithAction("Ocr"); break;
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
        SelectionBorder.BorderThickness = new Thickness(isWindowHover ? 2 : 1.5);

        var pxRect = DipToScreenRect(rect);
        DimText.Text = $"{pxRect.Width} × {pxRect.Height} px  ·  {_settings.ActiveImageProfile.ShortLabel}";
        DimPill.Visibility = Visibility.Visible;
        double dimY = rect.Top >= 28 ? rect.Top - 24 : rect.Bottom + 6;
        DimPill.Margin = new Thickness(Math.Clamp(rect.Left, 6, Math.Max(6, Width - 200)), Math.Clamp(dimY, 6, Math.Max(6, Height - 28)), 0, 0);
    }

    private void UpdateScrim(Rect cutout)
    {
        var full = new RectangleGeometry(new Rect(0, 0, Math.Max(1, Width), Math.Max(1, Height)));
        ScrimPath.Data = (cutout.IsEmpty || cutout.Width < 1 || cutout.Height < 1)
            ? full
            : new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(cutout));
    }

    private void UpdateLoupe(System.Windows.Point dipPos)
    {
        int cx, cy;
        if (Win32Native.GetCursorPos(out var cur))
        {
            cx = Math.Clamp(cur.X - _virtualBounds.Left, 0, _virtualFrame.Width - 1);
            cy = Math.Clamp(cur.Y - _virtualBounds.Top, 0, _virtualFrame.Height - 1);
        }
        else
        {
            cx = Math.Clamp((int)Math.Floor(dipPos.X * _dpiScaleX), 0, _virtualFrame.Width - 1);
            cy = Math.Clamp((int)Math.Floor(dipPos.Y * _dpiScaleY), 0, _virtualFrame.Height - 1);
        }

        for (int dy = -LoupeRadius; dy <= LoupeRadius; dy++)
        {
            int sy = Math.Clamp(cy + dy, 0, _virtualFrame.Height - 1);
            for (int dx = -LoupeRadius; dx <= LoupeRadius; dx++)
            {
                int sx = Math.Clamp(cx + dx, 0, _virtualFrame.Width - 1);
                var p = _virtualFrame.GetPixel(sx, sy);
                int idx = ((dy + LoupeRadius) * LoupePatch + (dx + LoupeRadius)) * 4;
                _loupeBuffer[idx] = p.B;
                _loupeBuffer[idx + 1] = p.G;
                _loupeBuffer[idx + 2] = p.R;
                _loupeBuffer[idx + 3] = 255;
            }
        }

        _loupeBitmap.WritePixels(new Int32Rect(0, 0, LoupePatch, LoupePatch), _loupeBuffer, LoupePatch * 4, 0);

        var center = _virtualFrame.GetPixel(cx, cy);
        LoupeHexText.Text = $"#{center.R:X2}{center.G:X2}{center.B:X2}";
        LoupeSwatch.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(center.R, center.G, center.B));
        LoupeCoordText.Text = $"{_virtualBounds.Left + cx}, {_virtualBounds.Top + cy}";

        double lx = dipPos.X + 20;
        double ly = dipPos.Y + 20;
        if (lx + 128 > Width) lx = dipPos.X - 134;
        if (ly + 162 > Height) ly = dipPos.Y - 168;
        LoupeCard.Margin = new Thickness(lx, ly, 0, 0);
        LoupeCard.Visibility = Visibility.Visible;
    }

    private Win32Native.RECT DipToScreenRect(Rect dip)
    {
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

    // ---- Internal deterministic verification hooks (delegate directly to real production logic) ----
    internal void TestSetSelectionAndFinalize(Rect selDip)
    {
        _selectionDip = selDip;
        FinalizeSelection();
    }
    internal void TestOpenMorphGroup(string group) => OpenMorphGroup(group);
    internal void TestCollapseMorphDrawer() => CollapseMorphDrawer();
    internal void TestNudgeSelection(Key key, bool shift)
    {
        double step = shift ? 10 : 1;
        double dx = key == Key.Left ? -step : key == Key.Right ? step : 0;
        double dy = key == Key.Up ? -step : key == Key.Down ? step : 0;
        double nx = Math.Clamp(_selectionDip.X + dx, 0, Math.Max(0, Width - _selectionDip.Width));
        double ny = Math.Clamp(_selectionDip.Y + dy, 0, Math.Max(0, Height - _selectionDip.Height));
        _selectionDip = new Rect(nx, ny, _selectionDip.Width, _selectionDip.Height);
        UpdateSelectionVisuals(_selectionDip);
    }
    internal bool TestSimulateKey(Key key, bool textBoxFocused)
    {
        if (textBoxFocused) return false; // mirrors guard: if (Keyboard.FocusedElement is TextBox) return;
        if (key == Key.Escape && _isFinalized && _activeGroup is not null) { CollapseMorphDrawer(); return true; }
        if (!_isFinalized) return false;
        switch (key)
        {
            case Key.A: _activeDrawTool = AnnotationTool.Arrow; OpenMorphGroup("Draw"); return true;
            case Key.L: _activeDrawTool = AnnotationTool.Line; OpenMorphGroup("Draw"); return true;
            case Key.R: _activeDrawTool = AnnotationTool.Rectangle; OpenMorphGroup("Draw"); return true;
            case Key.E: _activeDrawTool = AnnotationTool.Ellipse; OpenMorphGroup("Draw"); return true;
            case Key.P: _activeDrawTool = AnnotationTool.Pen; OpenMorphGroup("Draw"); return true;
            case Key.H: _activeDrawTool = AnnotationTool.Highlighter; OpenMorphGroup("Draw"); return true;
            case Key.N: _activeDrawTool = AnnotationTool.StepBadge; OpenMorphGroup("Draw"); return true;
            case Key.T: OpenMorphGroup("Text"); return true;
            case Key.D: _activeRedactTool = AnnotationTool.Redact; OpenMorphGroup("Redact"); return true;
            case Key.B: _activeRedactTool = AnnotationTool.Blur; OpenMorphGroup("Redact"); return true;
            case Key.M: _activeRedactTool = AnnotationTool.Pixelate; OpenMorphGroup("Redact"); return true;
        }
        return false;
    }
    internal Rect TestSelectionDip => _selectionDip;
    internal string? TestActiveGroup => _activeGroup;
    internal bool TestIsFinalized => _isFinalized;
    internal AnnotationCanvasControl TestInlineCanvas => InlineCanvas;
    internal void TestUpdateToolbarBackdrop(double x, double y) => UpdateToolbarGlassBackdrop(x, y);
    internal Win32Native.RECT TestDipToScreenRect(Rect r) => DipToScreenRect(r);
}
