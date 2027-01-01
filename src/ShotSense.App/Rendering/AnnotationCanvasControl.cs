using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShotSense.App.Models;
using ShotSense.Core.Capture;
using ShotSense.Core.Effects;
using ShotSense.Core.Ocr;

namespace ShotSense.App.Rendering;

/// <summary>
/// Reusable high-DPI annotation canvas supporting live vector tools (arrow, line, rect, ellipse,
/// pen, highlighter, numbered step badge, inline text) AND real-pixel sensitive-info redaction
/// (Gaussian blur, pixelate/mosaic, solid redact) plus interactive OCR word highlight overlays.
/// Used identically in both the quick floating post-capture toolbar and the full Studio Editor.
/// </summary>
public sealed class AnnotationCanvasControl : FrameworkElement
{
    private CaptureFrame? _baseFrame;
    private BitmapSource? _baseBitmap;
    private readonly List<AnnotationItem> _items = [];
    private readonly Stack<List<AnnotationItem>> _undoStack = new();
    private readonly Stack<List<AnnotationItem>> _redoStack = new();
    private readonly Dictionary<Guid, BitmapSource> _effectCache = new();

    private AnnotationItem? _activeDraft;
    private AnnotationItem? _selectedItem;
    private System.Windows.Point _dragStart;
    private System.Windows.Point _lastMovePoint;
    private bool _isDraggingSelection;
    private int _activeResizeHandle = -1; // 0=TL, 1=TR, 2=BL, 3=BR
    private TextBox? _inlineTextBox;
    private Canvas? _overlayHost;
    private OcrExtractionResult? _ocrResult;
    private OcrWordBox? _hoveredWord;

    private System.Windows.Media.Color GetThemeAccent()
    {
        if (TryFindResource("Color.Accent") is System.Windows.Media.Color c)
            return c;
        return System.Windows.Media.Color.FromRgb(20, 184, 166);
    }

    public AnnotationTool ActiveTool { get; set; } = AnnotationTool.Arrow;
    public System.Windows.Media.Color StrokeColor { get; set; } = System.Windows.Media.Color.FromRgb(20, 184, 166);
    public double Thickness { get; set; } = 3.5;
    public double EffectIntensity { get; set; } = 16;
    public double FontSize { get; set; } = 20;
    public double AnnotationOpacity { get; set; } = 1.0;
    public bool ShapeFilled { get; set; }
    public bool TextBold { get; set; } = true;
    public int NextStepNumber { get; set; } = 1;
    public bool ShowOcrOverlay { get; set; }
    public bool ReadOnly { get; set; }

    public int AnnotationCount => _items.Count;
    public bool HasRedactions => _items.Any(i => i.Tool is AnnotationTool.Redact or AnnotationTool.Blur or AnnotationTool.Pixelate);
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public CaptureFrame? BaseFrame => _baseFrame;
    public AnnotationItem? SelectedItem => _selectedItem;
    public bool IsDirty => _items.Count > 0 || _undoStack.Count > 0;

    public event Action? StateChanged;
    public event Action? ContentEdited;
    public event Action<string>? OcrTextClicked;
    public event Action<Rect>? CropRequested;

    private void RaiseContentEdited()
    {
        ContentEdited?.Invoke();
        StateChanged?.Invoke();
    }

    public AnnotationCanvasControl()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = System.Windows.Input.Cursors.Cross;
    }

    public void AttachInlineTextHost(Canvas host)
    {
        _overlayHost = host;
    }

    public void SetBaseFrame(CaptureFrame frame, bool clearHistory = false)
    {
        _baseFrame = frame;
        _baseBitmap = FrameBitmapBridge.ToBitmapSource(frame);
        _effectCache.Clear();
        if (clearHistory)
        {
            _items.Clear();
            _undoStack.Clear();
            _redoStack.Clear();
            _selectedItem = null;
        }
        Width = frame.Width;
        Height = frame.Height;
        InvalidateMeasure();
        InvalidateVisual();
    }

    public void ApplyCrop(Rect cropRect)
    {
        if (_baseFrame is null) return;
        int x = Math.Clamp((int)Math.Floor(cropRect.X), 0, _baseFrame.Width - 1);
        int y = Math.Clamp((int)Math.Floor(cropRect.Y), 0, _baseFrame.Height - 1);
        int w = Math.Clamp((int)Math.Ceiling(cropRect.Width), 1, _baseFrame.Width - x);
        int h = Math.Clamp((int)Math.Ceiling(cropRect.Height), 1, _baseFrame.Height - y);
        if (w < 4 || h < 4) return;

        var cropped = _baseFrame.Crop(x, y, w, h);
        // Translate existing annotations cleanly into cropped coordinate space
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            _items[i].Translate(-x, -y);
            if (!_items[i].Bounds.IntersectsWith(new Rect(0, 0, w, h)))
                _items.RemoveAt(i);
        }
        _effectCache.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        SetBaseFrame(cropped);
        RaiseContentEdited();
    }

    public void SetOcrOverlay(OcrExtractionResult? result, bool show)
    {
        _ocrResult = result;
        ShowOcrOverlay = show;
        Cursor = show ? System.Windows.Input.Cursors.IBeam : GetCursorForTool(ActiveTool);
        InvalidateVisual();
    }

    public void SetTool(AnnotationTool tool)
    {
        CommitInlineText();
        ActiveTool = tool;
        if (tool != AnnotationTool.Select)
            _selectedItem = null;
        Cursor = ShowOcrOverlay ? System.Windows.Input.Cursors.IBeam : GetCursorForTool(tool);
        InvalidateVisual();
    }

    public void LoadAnnotations(IEnumerable<AnnotationItem> items)
    {
        _items.Clear();
        _effectCache.Clear();
        _undoStack.Clear();
        _redoStack.Clear();
        foreach (var item in items)
            _items.Add(item.Clone());
        NextStepNumber = _items.Where(i => i.Tool == AnnotationTool.StepBadge).Select(i => i.StepNumber).DefaultIfEmpty(0).Max() + 1;
        InvalidateVisual();
        StateChanged?.Invoke();
    }

    public IReadOnlyList<AnnotationItem> GetAnnotationsSnapshot()
    {
        return _items.Select(i => i.Clone()).ToList();
    }

    public void Undo()
    {
        CommitInlineText();
        if (_undoStack.Count == 0) return;
        _redoStack.Push(CloneList(_items));
        _items.Clear();
        _items.AddRange(_undoStack.Pop());
        _selectedItem = null;
        _effectCache.Clear();
        InvalidateVisual();
        RaiseContentEdited();
    }

    public void Redo()
    {
        CommitInlineText();
        if (_redoStack.Count == 0) return;
        _undoStack.Push(CloneList(_items));
        _items.Clear();
        _items.AddRange(_redoStack.Pop());
        _selectedItem = null;
        _effectCache.Clear();
        InvalidateVisual();
        RaiseContentEdited();
    }

    public void DeleteSelected()
    {
        if (_selectedItem is null) return;
        PushUndoSnapshot();
        _items.Remove(_selectedItem);
        _effectCache.Remove(_selectedItem.Id);
        _selectedItem = null;
        InvalidateVisual();
        RaiseContentEdited();
    }

    public void ClearAll()
    {
        if (_items.Count == 0) return;
        PushUndoSnapshot();
        _items.Clear();
        _effectCache.Clear();
        _selectedItem = null;
        NextStepNumber = 1;
        InvalidateVisual();
        RaiseContentEdited();
    }

    private void PushUndoSnapshot()
    {
        _undoStack.Push(CloneList(_items));
        _redoStack.Clear();
    }

    private static List<AnnotationItem> CloneList(List<AnnotationItem> list) =>
        list.Select(i => i.Clone()).ToList();

    private static System.Windows.Input.Cursor GetCursorForTool(AnnotationTool tool) => tool switch
    {
        AnnotationTool.Select => System.Windows.Input.Cursors.Arrow,
        AnnotationTool.Text => System.Windows.Input.Cursors.IBeam,
        _ => System.Windows.Input.Cursors.Cross
    };

    protected override System.Windows.Size MeasureOverride(System.Windows.Size availableSize)
    {
        return _baseFrame is null
            ? new System.Windows.Size(0, 0)
            : new System.Windows.Size(_baseFrame.Width, _baseFrame.Height);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (_baseFrame is null) return;
        Focus();
        if (HandlePointerDown(e.GetPosition(this), e.ChangedButton))
            CaptureMouse();
    }

    internal bool HandlePointerDown(System.Windows.Point rawPt, MouseButton button = MouseButton.Left)
    {
        if (_baseFrame is null) return false;
        var pt = ClampToFrame(rawPt);

        if (ShowOcrOverlay && _ocrResult is not null)
        {
            var hit = FindWordAt(pt);
            if (hit is not null)
                OcrTextClicked?.Invoke(hit.Text);
            return false;
        }

        if (ReadOnly || button != MouseButton.Left) return false;

        CommitInlineText();

        if (ActiveTool == AnnotationTool.Select)
        {
            if (_selectedItem is not null && CanResizeItem(_selectedItem))
            {
                int handle = HitTestResizeHandle(_selectedItem, pt);
                if (handle >= 0)
                {
                    PushUndoSnapshot();
                    _activeResizeHandle = handle;
                    _lastMovePoint = pt;
                    return true;
                }
            }

            _selectedItem = _items.LastOrDefault(i => i.HitTest(pt));
            if (_selectedItem is not null)
            {
                PushUndoSnapshot();
                _isDraggingSelection = true;
                _lastMovePoint = pt;
                InvalidateVisual();
                StateChanged?.Invoke();
                return true;
            }
            InvalidateVisual();
            StateChanged?.Invoke();
            return false;
        }

        if (ActiveTool == AnnotationTool.StepBadge)
        {
            PushUndoSnapshot();
            _items.Add(new AnnotationItem
            {
                Tool = AnnotationTool.StepBadge,
                StrokeColor = StrokeColor,
                FontSize = FontSize,
                Opacity = AnnotationOpacity,
                Start = pt,
                End = pt,
                StepNumber = NextStepNumber++
            });
            InvalidateVisual();
            RaiseContentEdited();
            return false;
        }

        if (ActiveTool == AnnotationTool.Text)
        {
            SpawnInlineTextBox(pt);
            return false;
        }

        _dragStart = pt;
        _activeDraft = new AnnotationItem
        {
            Tool = ActiveTool,
            StrokeColor = StrokeColor,
            Thickness = ActiveTool == AnnotationTool.Highlighter ? Math.Max(14, Thickness * 4.2) : Thickness,
            EffectIntensity = EffectIntensity,
            FontSize = FontSize,
            Opacity = AnnotationOpacity,
            Filled = ShapeFilled,
            IsBold = TextBold,
            Start = pt,
            End = pt,
            Points = [pt]
        };
        InvalidateVisual();
        return true;
    }

    internal void HandlePointerMove(System.Windows.Point rawPt, bool shiftDown = false)
    {
        if (_baseFrame is null) return;
        var pt = ClampToFrame(rawPt);

        if (ShowOcrOverlay && _ocrResult is not null)
        {
            var hit = FindWordAt(pt);
            if (!Equals(hit, _hoveredWord))
            {
                _hoveredWord = hit;
                InvalidateVisual();
            }
            return;
        }

        if (_activeResizeHandle >= 0 && _selectedItem is not null)
        {
            ResizeSelectedItem(_selectedItem, _activeResizeHandle, pt);
            if (_selectedItem.Tool is AnnotationTool.Blur or AnnotationTool.Pixelate)
                _effectCache.Remove(_selectedItem.Id);
            InvalidateVisual();
            return;
        }

        if (_isDraggingSelection && _selectedItem is not null)
        {
            double dx = pt.X - _lastMovePoint.X;
            double dy = pt.Y - _lastMovePoint.Y;
            _selectedItem.Translate(dx, dy);
            if (_selectedItem.Tool is AnnotationTool.Blur or AnnotationTool.Pixelate)
                _effectCache.Remove(_selectedItem.Id);
            _lastMovePoint = pt;
            InvalidateVisual();
            return;
        }

        if (ActiveTool == AnnotationTool.Select && _selectedItem is not null && CanResizeItem(_selectedItem))
        {
            int hoverHandle = HitTestResizeHandle(_selectedItem, pt);
            Cursor = hoverHandle switch
            {
                0 or 3 => System.Windows.Input.Cursors.SizeNWSE,
                1 or 2 => System.Windows.Input.Cursors.SizeNESW,
                _ => _selectedItem.HitTest(pt) ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Arrow
            };
        }

        if (_activeDraft is null) return;

        if (_activeDraft.Tool is AnnotationTool.Pen or AnnotationTool.Highlighter)
        {
            var prev = _activeDraft.Points[^1];
            if ((pt - prev).Length >= 1.8)
                _activeDraft.Points.Add(pt);
        }
        else
        {
            if (shiftDown &&
                _activeDraft.Tool is AnnotationTool.Rectangle or AnnotationTool.Ellipse)
            {
                double dx = pt.X - _dragStart.X;
                double dy = pt.Y - _dragStart.Y;
                double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                pt = new System.Windows.Point(_dragStart.X + Math.Sign(dx) * side, _dragStart.Y + Math.Sign(dy) * side);
            }
            _activeDraft.End = pt;
            if (_activeDraft.Tool is AnnotationTool.Blur or AnnotationTool.Pixelate)
                _effectCache.Remove(_activeDraft.Id);
        }
        InvalidateVisual();
    }

    internal void HandlePointerUp()
    {
        if (_activeResizeHandle >= 0)
        {
            _activeResizeHandle = -1;
            RaiseContentEdited();
            return;
        }
        if (_isDraggingSelection)
        {
            _isDraggingSelection = false;
            RaiseContentEdited();
            return;
        }

        if (_activeDraft is null) return;

        bool valid = _activeDraft.Tool is AnnotationTool.Pen or AnnotationTool.Highlighter
            ? _activeDraft.Points.Count >= 2
            : (_activeDraft.End - _activeDraft.Start).Length >= 4;

        if (valid)
        {
            if (_activeDraft.Tool == AnnotationTool.Crop)
            {
                var cropRect = _activeDraft.Bounds;
                _activeDraft = null;
                InvalidateVisual();
                CropRequested?.Invoke(cropRect);
                return;
            }
            PushUndoSnapshot();
            _items.Add(_activeDraft);
            TrimEffectCache();
            RaiseContentEdited();
        }
        _activeDraft = null;
        InvalidateVisual();
    }

    internal TextBox? ActiveInlineTextBox => _inlineTextBox;
    internal void CancelInlineTextPublic() => CancelInlineText();

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        HandlePointerMove(e.GetPosition(this), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_activeResizeHandle >= 0 || _isDraggingSelection || _activeDraft is not null)
            ReleaseMouseCapture();
        HandlePointerUp();
    }

    private static bool CanResizeItem(AnnotationItem item) =>
        item.Tool is AnnotationTool.Line or AnnotationTool.Arrow or AnnotationTool.Rectangle
            or AnnotationTool.Ellipse or AnnotationTool.Blur or AnnotationTool.Pixelate or AnnotationTool.Redact;

    private static int HitTestResizeHandle(AnnotationItem item, System.Windows.Point pt)
    {
        var b = item.Bounds;
        b.Inflate(4, 4);
        var handles = new[] { b.TopLeft, b.TopRight, b.BottomLeft, b.BottomRight };
        for (int i = 0; i < handles.Length; i++)
        {
            if ((pt - handles[i]).Length <= 9.0)
                return i;
        }
        return -1;
    }

    private static void ResizeSelectedItem(AnnotationItem item, int handle, System.Windows.Point pt)
    {
        if (item.Tool is AnnotationTool.Line or AnnotationTool.Arrow)
        {
            // Keep endpoint drag aligned to nearest dragged corner
            if (handle is 0 or 2) item.Start = pt;
            else item.End = pt;
            return;
        }

        var b = item.Bounds;
        double left = b.Left, top = b.Top, right = b.Right, bottom = b.Bottom;
        switch (handle)
        {
            case 0: left = Math.Min(pt.X, right - 4); top = Math.Min(pt.Y, bottom - 4); break;
            case 1: right = Math.Max(pt.X, left + 4); top = Math.Min(pt.Y, bottom - 4); break;
            case 2: left = Math.Min(pt.X, right - 4); bottom = Math.Max(pt.Y, top + 4); break;
            case 3: right = Math.Max(pt.X, left + 4); bottom = Math.Max(pt.Y, top + 4); break;
        }
        item.Start = new System.Windows.Point(left, top);
        item.End = new System.Windows.Point(right, bottom);
    }

    private void TrimEffectCache()
    {
        var liveIds = _items.Select(i => i.Id).ToHashSet();
        foreach (var stale in _effectCache.Keys.Where(k => !liveIds.Contains(k)).ToList())
            _effectCache.Remove(stale);
    }

    private void SpawnInlineTextBox(System.Windows.Point pt)
    {
        if (_overlayHost is null)
        {
            // Fallback: prompt simple annotation label immediately if no inline canvas host exists
            PushUndoSnapshot();
            _items.Add(new AnnotationItem
            {
                Tool = AnnotationTool.Text,
                StrokeColor = StrokeColor,
                FontSize = FontSize,
                Start = pt,
                End = pt,
                Text = "Note"
            });
            InvalidateVisual();
            StateChanged?.Invoke();
            return;
        }

        var tb = new TextBox
        {
            FontSize = FontSize,
            FontWeight = TextBold ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = new SolidColorBrush(StrokeColor),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(205, 13, 18, 28)),
            BorderBrush = new SolidColorBrush(StrokeColor),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(6, 2, 6, 2),
            MinWidth = 80,
            AcceptsReturn = false,
            CaretBrush = new SolidColorBrush(Colors.White),
            Tag = pt
        };

        Canvas.SetLeft(tb, pt.X);
        Canvas.SetTop(tb, pt.Y);
        tb.KeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Enter) { CommitInlineText(); ke.Handled = true; }
            else if (ke.Key == Key.Escape) { CancelInlineText(); ke.Handled = true; }
        };
        tb.LostFocus += (_, _) =>
        {
            if (ReferenceEquals(_inlineTextBox, tb))
                CommitInlineText();
        };

        _inlineTextBox = tb;
        _overlayHost.Children.Add(tb);
        tb.Focus();
    }

    public void CommitInlineText()
    {
        if (_inlineTextBox is null) return;
        var tb = _inlineTextBox;
        _inlineTextBox = null;
        _overlayHost?.Children.Remove(tb);

        string text = tb.Text.Trim();
        if (!string.IsNullOrEmpty(text) && tb.Tag is System.Windows.Point pt)
        {
            PushUndoSnapshot();
            _items.Add(new AnnotationItem
            {
                Tool = AnnotationTool.Text,
                StrokeColor = StrokeColor,
                FontSize = FontSize,
                Opacity = AnnotationOpacity,
                IsBold = TextBold,
                Start = pt,
                End = pt,
                Text = text
            });
            InvalidateVisual();
            RaiseContentEdited();
        }
    }

    private void CancelInlineText()
    {
        if (_inlineTextBox is null) return;
        _overlayHost?.Children.Remove(_inlineTextBox);
        _inlineTextBox = null;
    }

    private System.Windows.Point ClampToFrame(System.Windows.Point p) =>
        _baseFrame is null
            ? p
            : new System.Windows.Point(Math.Clamp(p.X, 0, _baseFrame.Width), Math.Clamp(p.Y, 0, _baseFrame.Height));

    private OcrWordBox? FindWordAt(System.Windows.Point pt)
    {
        if (_ocrResult is null) return null;
        foreach (var line in _ocrResult.Lines)
        {
            foreach (var word in line.Words)
            {
                var r = new Rect(word.X - 2, word.Y - 2, word.Width + 4, word.Height + 4);
                if (r.Contains(pt)) return word;
            }
        }
        return null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_baseBitmap is null || _baseFrame is null) return;

        dc.DrawImage(_baseBitmap, new Rect(0, 0, _baseFrame.Width, _baseFrame.Height));

        foreach (var item in _items)
            RenderItem(dc, item, isDraft: false);

        if (_activeDraft is not null)
            RenderItem(dc, _activeDraft, isDraft: true);

        if (_selectedItem is not null && !ShowOcrOverlay)
        {
            var b = _selectedItem.Bounds;
            b.Inflate(4, 4);
            var accent = GetThemeAccent();
            var dashPen = new System.Windows.Media.Pen(new SolidColorBrush(accent), 1.5)
            {
                DashStyle = new DashStyle([4, 3], 0)
            };
            dc.DrawRectangle(null, dashPen, b);
            DrawHandle(dc, b.TopLeft);
            DrawHandle(dc, b.TopRight);
            DrawHandle(dc, b.BottomLeft);
            DrawHandle(dc, b.BottomRight);
        }

        if (ShowOcrOverlay && _ocrResult is not null)
        {
            var accent = GetThemeAccent();
            var normalFill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(42, accent.R, accent.G, accent.B));
            var hoverFill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, accent.R, accent.G, accent.B));
            var normalPen = new System.Windows.Media.Pen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(160, accent.R, accent.G, accent.B)), 1.0);

            foreach (var line in _ocrResult.Lines)
            {
                foreach (var w in line.Words)
                {
                    var r = new Rect(w.X, w.Y, Math.Max(4, w.Width), Math.Max(4, w.Height));
                    bool isHot = Equals(w, _hoveredWord);
                    dc.DrawRoundedRectangle(isHot ? hoverFill : normalFill, normalPen, r, 2, 2);
                }
            }
        }
    }

    private void DrawHandle(DrawingContext dc, System.Windows.Point center)
    {
        dc.DrawEllipse(
            System.Windows.Media.Brushes.White,
            new System.Windows.Media.Pen(new SolidColorBrush(GetThemeAccent()), 1.5),
            center, 4.5, 4.5);
    }

    private void RenderItem(DrawingContext dc, AnnotationItem item, bool isDraft)
    {
        byte alpha = (byte)Math.Clamp(Math.Round(item.Opacity * 255.0), 26, 255);
        var effColor = System.Windows.Media.Color.FromArgb(alpha, item.StrokeColor.R, item.StrokeColor.G, item.StrokeColor.B);
        var brush = new SolidColorBrush(effColor);
        var pen = new System.Windows.Media.Pen(brush, item.Thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };

        switch (item.Tool)
        {
            case AnnotationTool.Line:
                dc.DrawLine(pen, item.Start, item.End);
                break;

            case AnnotationTool.Arrow:
                DrawArrow(dc, pen, brush, item.Start, item.End, item.Thickness);
                break;

            case AnnotationTool.Rectangle:
                dc.DrawRoundedRectangle(item.Filled ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(45, item.StrokeColor.R, item.StrokeColor.G, item.StrokeColor.B)) : null, pen, item.Bounds, 4, 4);
                break;

            case AnnotationTool.Ellipse:
                var eb = item.Bounds;
                dc.DrawEllipse(
                    item.Filled ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(45, item.StrokeColor.R, item.StrokeColor.G, item.StrokeColor.B)) : null,
                    pen,
                    new System.Windows.Point(eb.X + eb.Width / 2, eb.Y + eb.Height / 2),
                    eb.Width / 2,
                    eb.Height / 2);
                break;

            case AnnotationTool.Pen:
                DrawPolyline(dc, pen, item.Points);
                break;

            case AnnotationTool.Highlighter:
                var hlColor = System.Windows.Media.Color.FromArgb((byte)Math.Clamp(Math.Round(95 * item.Opacity), 16, 220), item.StrokeColor.R, item.StrokeColor.G, item.StrokeColor.B);
                var hlPen = new System.Windows.Media.Pen(new SolidColorBrush(hlColor), item.Thickness)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round
                };
                DrawPolyline(dc, hlPen, item.Points);
                break;

            case AnnotationTool.StepBadge:
                double r = Math.Max(13, item.FontSize * 0.78);
                dc.DrawEllipse(
                    new SolidColorBrush(System.Windows.Media.Color.FromArgb(95, 0, 0, 0)),
                    null,
                    new System.Windows.Point(item.Start.X, item.Start.Y + 2), r, r);
                dc.DrawEllipse(brush, new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, 2), item.Start, r, r);
                double lum = 0.299 * item.StrokeColor.R + 0.587 * item.StrokeColor.G + 0.114 * item.StrokeColor.B;
                var textBrush = lum > 165 ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;
                var ft = new FormattedText(
                    item.StepNumber.ToString(CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture,
                    System.Windows.FlowDirection.LeftToRight,
                    new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    item.FontSize * 0.85,
                    textBrush,
                    1.0);
                dc.DrawText(ft, new System.Windows.Point(item.Start.X - ft.Width / 2, item.Start.Y - ft.Height / 2));
                break;

            case AnnotationTool.Text:
                if (!string.IsNullOrEmpty(item.Text))
                {
                    var textFt = new FormattedText(
                        item.Text,
                        CultureInfo.InvariantCulture,
                        System.Windows.FlowDirection.LeftToRight,
                        new Typeface(new System.Windows.Media.FontFamily("Segoe UI"), FontStyles.Normal, item.IsBold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                        item.FontSize,
                        brush,
                        1.0);
                    var pill = new Rect(item.Start.X - 6, item.Start.Y - 3, textFt.Width + 12, textFt.Height + 6);
                    dc.DrawRoundedRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)Math.Round(190 * item.Opacity), 12, 17, 27)), null, pill, 5, 5);
                    dc.DrawText(textFt, item.Start);
                }
                break;

            case AnnotationTool.Blur:
            case AnnotationTool.Pixelate:
                DrawEffectRect(dc, item, isDraft);
                break;

            case AnnotationTool.Crop:
                var cropAccent = GetThemeAccent();
                var cropPen = new System.Windows.Media.Pen(new SolidColorBrush(cropAccent), 1.5)
                {
                    DashStyle = new DashStyle([5, 3], 0)
                };
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, cropAccent.R, cropAccent.G, cropAccent.B)), cropPen, item.Bounds);
                break;

            case AnnotationTool.Redact:
                // Sharp 100% opaque pixel-aligned blackout rectangle — compute Floor(left/top)..Ceiling(right/bottom) to eliminate fractional 1px gaps!
                var rb = item.Bounds;
                double rl = Math.Floor(rb.Left);
                double rt = Math.Floor(rb.Top);
                double rr = Math.Ceiling(rb.Right);
                double rd = Math.Ceiling(rb.Bottom);
                dc.DrawRectangle(System.Windows.Media.Brushes.Black, null, new Rect(rl, rt, Math.Max(1, rr - rl), Math.Max(1, rd - rt)));
                break;
        }
    }

    private void DrawEffectRect(DrawingContext dc, AnnotationItem item, bool isDraft)
    {
        if (_baseFrame is null) return;
        var b = item.Bounds;
        int x = Math.Clamp((int)Math.Floor(b.Left), 0, _baseFrame.Width - 1);
        int y = Math.Clamp((int)Math.Floor(b.Top), 0, _baseFrame.Height - 1);
        int xEnd = Math.Clamp((int)Math.Ceiling(b.Right), x + 1, _baseFrame.Width);
        int yEnd = Math.Clamp((int)Math.Ceiling(b.Bottom), y + 1, _baseFrame.Height);
        int w = xEnd - x;
        int h = yEnd - y;

        BitmapSource processed;
        if (!isDraft && _effectCache.TryGetValue(item.Id, out var cached))
        {
            processed = cached;
        }
        else
        {
            var crop = _baseFrame.Crop(x, y, w, h);
            var outFrame = item.Tool == AnnotationTool.Blur
                ? PixelEffects.ApplyGaussianBlur(crop, (int)Math.Round(item.EffectIntensity))
                : PixelEffects.ApplyPixelate(crop, Math.Max(4, (int)Math.Round(item.EffectIntensity * 0.75)));
            processed = FrameBitmapBridge.ToBitmapSource(outFrame);
            if (!isDraft)
                _effectCache[item.Id] = processed;
        }

        dc.DrawImage(processed, new Rect(x, y, w, h));

        if (isDraft)
        {
            var ac = GetThemeAccent();
            var outline = new System.Windows.Media.Pen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(210, ac.R, ac.G, ac.B)), 1.5)
            {
                DashStyle = new DashStyle([4, 3], 0)
            };
            dc.DrawRectangle(null, outline, new Rect(x, y, w, h));
        }
    }

    private static void DrawPolyline(DrawingContext dc, System.Windows.Media.Pen pen, List<System.Windows.Point> pts)
    {
        if (pts.Count < 2) return;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], false, false);
            ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private static void DrawArrow(DrawingContext dc, System.Windows.Media.Pen pen, System.Windows.Media.Brush brush, System.Windows.Point start, System.Windows.Point end, double thickness)
    {
        Vector dir = end - start;
        double len = dir.Length;
        if (len < 2) return;
        dir.Normalize();

        double headLen = Math.Clamp(thickness * 4.2, 12, 34);
        double headWidth = headLen * 0.62;
        if (headLen > len * 0.65) headLen = len * 0.65;

        var shaftEnd = end - dir * (headLen * 0.72);
        dc.DrawLine(pen, start, shaftEnd);

        var perp = new Vector(-dir.Y, dir.X);
        var p1 = end;
        var p2 = end - dir * headLen + perp * (headWidth / 2);
        var p3 = end - dir * headLen - perp * (headWidth / 2);

        var headGeo = new StreamGeometry();
        using (var ctx = headGeo.Open())
        {
            ctx.BeginFigure(p1, true, true);
            ctx.LineTo(p2, true, false);
            ctx.LineTo(p3, true, false);
        }
        headGeo.Freeze();
        dc.DrawGeometry(brush, null, headGeo);
    }

    /// <summary>
    /// Losslessly exports the base capture at exact native physical pixel resolution.
    /// Fast-paths untouched captures directly from the raw BGRA32 buffer (zero resampling, bit-exact).
    /// </summary>
    public BitmapSource ExportFlattened(bool addBackdropFrame = false, int framePadding = 48, double cornerRadius = 14)
    {
        if (_baseFrame is null)
            throw new InvalidOperationException("No base frame loaded.");

        CommitInlineText();

        // Bit-exact fast path: zero WPF rasterization or color/rounding drift when unmodified!
        if (_items.Count == 0 && !addBackdropFrame)
            return FrameBitmapBridge.ToBitmapSource(_baseFrame);

        bool prevOcr = ShowOcrOverlay;
        var prevSel = _selectedItem;
        ShowOcrOverlay = false;
        _selectedItem = null;

        try
        {
            int imgW = _baseFrame.Width;
            int imgH = _baseFrame.Height;

            // Security hardening: permanently overwrite underlying pixels for every Blackout redaction
            // inside a working CaptureFrame clone so zero original RGB or alpha data can ever leak beneath overlays.
            BitmapSource exportBaseBitmap = _baseBitmap!;
            bool hasBlackout = _items.Any(i => i.Tool == AnnotationTool.Redact);
            if (hasBlackout)
            {
                var scrubbed = _baseFrame.Clone();
                foreach (var item in _items)
                {
                    if (item.Tool != AnnotationTool.Redact) continue;
                    var rb = item.Bounds;
                    int rx0 = (int)Math.Floor(rb.Left);
                    int ry0 = (int)Math.Floor(rb.Top);
                    int rx1 = (int)Math.Ceiling(rb.Right);
                    int ry1 = (int)Math.Ceiling(rb.Bottom);
                    PixelEffects.ApplySolidRedactInPlace(scrubbed, rx0, ry0, Math.Max(1, rx1 - rx0), Math.Max(1, ry1 - ry0), 0, 0, 0, 255);
                }
                exportBaseBitmap = FrameBitmapBridge.ToBitmapSource(scrubbed);
            }

            var dv = new DrawingVisual();
            // Keep underlying 1:1 captured pixels razor-sharp with zero bilinear softening
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
            using (var dc = dv.RenderOpen())
            {
                if (addBackdropFrame)
                {
                    int totalW = imgW + framePadding * 2;
                    int totalH = imgH + framePadding * 2;
                    var grad = new LinearGradientBrush(
                        System.Windows.Media.Color.FromRgb(17, 24, 39),
                        System.Windows.Media.Color.FromRgb(30, 41, 82),
                        new System.Windows.Point(0, 0),
                        new System.Windows.Point(1, 1));
                    dc.DrawRectangle(grad, null, new Rect(0, 0, totalW, totalH));

                    var accent = GetThemeAccent();
                    var radial = new RadialGradientBrush(
                        System.Windows.Media.Color.FromArgb(65, accent.R, accent.G, accent.B),
                        System.Windows.Media.Color.FromArgb(0, accent.R, accent.G, accent.B));
                    dc.DrawEllipse(radial, null, new System.Windows.Point(totalW * 0.15, totalH * 0.12), totalW * 0.55, totalH * 0.55);

                    // Drop shadow card
                    dc.DrawRoundedRectangle(
                        new SolidColorBrush(System.Windows.Media.Color.FromArgb(115, 0, 0, 0)),
                        null,
                        new Rect(framePadding, framePadding + 10, imgW, imgH),
                        cornerRadius, cornerRadius);

                    dc.PushTransform(new TranslateTransform(framePadding, framePadding));
                    dc.PushClip(new RectangleGeometry(new Rect(0, 0, imgW, imgH), cornerRadius, cornerRadius));
                    dc.DrawImage(exportBaseBitmap, new Rect(0, 0, imgW, imgH));
                    foreach (var item in _items)
                        RenderItem(dc, item, isDraft: false);
                    dc.Pop();
                    dc.Pop();

                    // Hairline specular border
                    dc.DrawRoundedRectangle(
                        null,
                        new System.Windows.Media.Pen(new SolidColorBrush(System.Windows.Media.Color.FromArgb(80, 255, 255, 255)), 1.5),
                        new Rect(framePadding, framePadding, imgW, imgH),
                        cornerRadius, cornerRadius);
                }
                else
                {
                    dc.DrawImage(exportBaseBitmap, new Rect(0, 0, imgW, imgH));
                    foreach (var item in _items)
                        RenderItem(dc, item, isDraft: false);
                }
            }

            int outW = addBackdropFrame ? imgW + framePadding * 2 : imgW;
            int outH = addBackdropFrame ? imgH + framePadding * 2 : imgH;
            return FrameBitmapBridge.RenderVisual(dv, outW, outH);
        }
        finally
        {
            ShowOcrOverlay = prevOcr;
            _selectedItem = prevSel;
            InvalidateVisual();
        }
    }
}
