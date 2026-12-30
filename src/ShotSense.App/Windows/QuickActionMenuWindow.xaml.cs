using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Native;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public sealed record QuickMenuAction(
    string Id,
    string Label,
    string KeyHint,
    string Hint,
    string GlyphKey,
    bool IsHero = false,
    bool IsDanger = false,
    bool IsAccent = false);

/// <summary>
/// Minimal, dynamic floating Quick Screen Menu summoned at the cursor (Ctrl+Alt+Shift+Q or Floating Bubble).
/// Uses pure WPF transparency with BackdropKind.None so Windows 11 never draws a DWM glass square around it,
/// paired with a velocity-preserving spring highlight pill and live contextual status hint.
/// </summary>
public partial class QuickActionMenuWindow : Window
{
    private const double ListRowHeight = 34.0;

    private static readonly QuickMenuAction[] HeroActions =
    [
        new("Region", "Region", "S", "Drag to capture", "Glyph.Region", IsHero: true, IsAccent: true),
        new("Window", "Window", "W", "Snap any window", "Glyph.Window", IsHero: true),
        new("Fullscreen", "Full", "F", "Capture full screen", "Glyph.Fullscreen", IsHero: true),
        new("Scroll", "Scroll", "L", "Stitch scrolling page", "Glyph.Scroll", IsHero: true)
    ];

    private static readonly QuickMenuAction[] ListActions =
    [
        new("RecordMp4", "Record MP4", "R", "H.264 video capture", "Glyph.Record", IsDanger: true),
        new("RecordGif", "Record GIF", "G", "Crisp animated loop", "Glyph.Gif"),
        new("Ocr", "OCR Text", "O", "Copy text offline", "Glyph.Ocr"),
        new("Ruler", "Ruler & Caliper", "M", "Measure exact pixels", "Glyph.Ruler"),
        new("ColorPicker", "Colour Picker", "C", "HEX, RGB & WCAG", "Glyph.Picker"),
        new("OpenFile", "Open File", "I", "Annotate any image", "Glyph.OpenFile")
    ];

    private readonly AppSettings _settings;
    private readonly Action<string> _onExecute;
    private readonly Action _onOpenHub;
    private readonly Action? _onOpenSettings;
    private readonly System.Windows.Point? _anchorScreenPx;
    private readonly List<Button> _heroButtons = [];
    private readonly List<Button> _listButtons = [];

    private SpringTracker? _pillYTracker;
    private SpringTracker? _pillOpacityTracker;
    private int _selectedIndex = -1; // 0..3 hero, 4..9 list
    private bool _pillHasPositioned;
    private bool _closing;

    public QuickActionMenuWindow(
        AppSettings settings,
        Action<string> onExecute,
        Action onOpenHub,
        System.Windows.Point? anchorScreenPx = null,
        Action? onOpenSettings = null)
    {
        InitializeComponent();
        _settings = settings;
        _onExecute = onExecute;
        _onOpenHub = onOpenHub;
        _onOpenSettings = onOpenSettings;
        _anchorScreenPx = anchorScreenPx;

        BuildHeroStrip();
        BuildActionList();

        _pillYTracker = SpringAnimator.Shared.CreateTracker(
            0,
            y => HighlightPillTransform.Y = y,
            SpringConfig.Snappy);
        _pillOpacityTracker = SpringAnimator.Shared.CreateTracker(
            0,
            o => ActiveHighlightPill.Opacity = Math.Clamp(o, 0, 1),
            SpringConfig.Snappy);

        Loaded += (_, _) =>
        {
            // BackdropKind.None + AllowsTransparency avoids the rectangular DWM acrylic glass square completely.
            WindowBackdropService.Apply(this, BackdropKind.None, _settings, excludeFromCapture: true);
            PositionNearAnchor();
            AnimateEntrance();
            Activate();
            Focus();
        };
    }

    private void BuildHeroStrip()
    {
        HeroStrip.Children.Clear();
        _heroButtons.Clear();

        for (int i = 0; i < HeroActions.Length; i++)
        {
            var act = HeroActions[i];
            int unifiedIdx = i;

            var btn = new Button
            {
                Style = (Style)FindResource("QuickHeroTile"),
                Height = 58,
                Margin = new Thickness(i == 0 ? 0 : 2, 0, i == HeroActions.Length - 1 ? 0 : 2, 0),
                Tag = act.Id,
                ToolTip = $"{act.Label} ({act.KeyHint})",
                Opacity = MotionPolicy.ShouldReduceMotion ? 1.0 : 0.0
            };

            if (act.IsAccent)
            {
                btn.SetResourceReference(BackgroundProperty, "Brush.AccentTint");
                btn.SetResourceReference(BorderBrushProperty, "Brush.BorderSubtle");
            }

            var cell = new Grid();

            var keyLabel = new TextBlock
            {
                Text = act.KeyHint,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 8.5,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 6, 0),
                Opacity = 0.55
            };
            keyLabel.SetResourceReference(TextBlock.ForegroundProperty, act.IsAccent ? "Brush.Accent" : "Brush.TextMuted");
            cell.Children.Add(keyLabel);

            var stack = new StackPanel
            {
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            };

            var icon = new TextBlock
            {
                Text = (string)FindResource(act.GlyphKey),
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Icons"),
                FontSize = 16,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, act.IsAccent ? "Brush.Accent" : "Brush.TextPrimary");
            stack.Children.Add(icon);

            var lbl = new TextBlock
            {
                Text = act.Label,
                FontSize = 10.5,
                FontWeight = act.IsAccent ? FontWeights.SemiBold : FontWeights.Medium,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, act.IsAccent ? "Brush.Accent" : "Brush.TextPrimary");
            stack.Children.Add(lbl);

            cell.Children.Add(stack);
            btn.Content = cell;

            btn.MouseEnter += (_, _) =>
            {
                SelectUnifiedIndex(unifiedIdx);
                keyLabel.Opacity = 0.95;
            };
            btn.MouseLeave += (_, _) =>
            {
                keyLabel.Opacity = 0.55;
                if (_selectedIndex == unifiedIdx)
                    ClearSelection();
            };
            btn.Click += (_, _) => TriggerAction(act.Id);
            System.Windows.Automation.AutomationProperties.SetName(btn, $"{act.Label} ({act.KeyHint})");

            SpringAnimator.Shared.AttachHoverSpring(btn, 1.045);
            HeroStrip.Children.Add(btn);
            _heroButtons.Add(btn);
        }
    }

    private void BuildActionList()
    {
        ActionsList.Children.Clear();
        _listButtons.Clear();

        for (int i = 0; i < ListActions.Length; i++)
        {
            var act = ListActions[i];
            int rowIdx = i;
            int unifiedIdx = HeroActions.Length + i;

            var btn = new Button
            {
                Style = (Style)FindResource("QuickListRow"),
                Tag = act.Id,
                ToolTip = $"{act.Label} ({act.KeyHint})",
                Opacity = MotionPolicy.ShouldReduceMotion ? 1.0 : 0.0
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconHost = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (act.IsDanger)
                iconHost.SetResourceReference(Border.BackgroundProperty, "Brush.DangerTint");

            var icon = new TextBlock
            {
                Text = (string)FindResource(act.GlyphKey),
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Icons"),
                FontSize = 12.5,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, act.IsDanger ? "Brush.Danger" : "Brush.TextSecondary");
            iconHost.Child = icon;
            Grid.SetColumn(iconHost, 0);
            row.Children.Add(iconHost);

            var lbl = new TextBlock
            {
                Text = act.Label,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
            Grid.SetColumn(lbl, 1);
            row.Children.Add(lbl);

            var keyBadge = new Border
            {
                MinWidth = 22,
                Height = 19,
                CornerRadius = new CornerRadius(9.5),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.78
            };
            keyBadge.SetResourceReference(Border.BackgroundProperty, "Brush.InputBg");
            keyBadge.SetResourceReference(Border.BorderBrushProperty, "Brush.BorderSubtle");
            var keyText = new TextBlock
            {
                Text = act.KeyHint,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 9.5,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            keyText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            keyBadge.Child = keyText;
            Grid.SetColumn(keyBadge, 2);
            row.Children.Add(keyBadge);

            btn.Content = row;
            btn.MouseEnter += (_, _) =>
            {
                SelectUnifiedIndex(unifiedIdx);
                keyBadge.Opacity = 1.0;
            };
            btn.MouseLeave += (_, _) => keyBadge.Opacity = 0.78;
            btn.Click += (_, _) => TriggerAction(act.Id);
            System.Windows.Automation.AutomationProperties.SetName(btn, $"{act.Label} ({act.KeyHint})");

            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(1, 1));
            tg.Children.Add(new TranslateTransform(0, MotionPolicy.ShouldReduceMotion ? 0 : 7));
            btn.RenderTransform = tg;
            btn.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

            ActionsList.Children.Add(btn);
            _listButtons.Add(btn);
        }
    }

    private void SelectUnifiedIndex(int unifiedIdx)
    {
        _selectedIndex = unifiedIdx;

        // Update hero tile hover highlight smoothly
        for (int i = 0; i < _heroButtons.Count; i++)
        {
            var btn = _heroButtons[i];
            var act = HeroActions[i];
            bool active = i == unifiedIdx;
            if (active)
            {
                btn.SetResourceReference(BackgroundProperty, act.IsAccent ? "Brush.AccentTint" : "Brush.SurfaceHover");
                btn.SetResourceReference(BorderBrushProperty, act.IsAccent ? "Brush.Accent" : "Brush.BorderSubtle");
            }
            else if (act.IsAccent)
            {
                btn.SetResourceReference(BackgroundProperty, "Brush.AccentTint");
                btn.SetResourceReference(BorderBrushProperty, "Brush.BorderSubtle");
            }
            else
            {
                btn.Background = System.Windows.Media.Brushes.Transparent;
                btn.BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
        }

        // Slide the magnetic spring highlight pill across list rows
        if (unifiedIdx >= HeroActions.Length)
        {
            int rowIdx = unifiedIdx - HeroActions.Length;
            double targetY = rowIdx * ListRowHeight;
            if (!_pillHasPositioned)
            {
                _pillYTracker?.SnapTo(targetY);
                _pillHasPositioned = true;
            }
            else
            {
                _pillYTracker?.SetTarget(targetY);
            }
            _pillOpacityTracker?.SetTarget(1.0);

            var act = ListActions[rowIdx];
            DynamicHintText.Text = $"{act.Hint} · {act.KeyHint}";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, act.IsDanger ? "Brush.Danger" : "Brush.Accent");
        }
        else if (unifiedIdx >= 0)
        {
            _pillOpacityTracker?.SetTarget(0.0);
            var act = HeroActions[unifiedIdx];
            DynamicHintText.Text = $"{act.Hint} · {act.KeyHint}";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Brush.Accent");
        }
    }

    private void ClearSelection()
    {
        _selectedIndex = -1;
        _pillHasPositioned = false;
        _pillOpacityTracker?.SetTarget(0.0);
        for (int i = 0; i < _heroButtons.Count; i++)
        {
            var act = HeroActions[i];
            if (act.IsAccent)
            {
                _heroButtons[i].SetResourceReference(BackgroundProperty, "Brush.AccentTint");
                _heroButtons[i].SetResourceReference(BorderBrushProperty, "Brush.BorderSubtle");
            }
            else
            {
                _heroButtons[i].Background = System.Windows.Media.Brushes.Transparent;
                _heroButtons[i].BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
        }
        DynamicHintText.Text = "ShotSense · Esc";
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Brush.Accent");
    }

    private void OnListMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_selectedIndex >= HeroActions.Length)
            ClearSelection();
    }

    /// <summary>
    /// Selects a list or hero action programmatically (used by live UI verification to capture active spring state).
    /// </summary>
    internal void HighlightActionForPreview(string actionId)
    {
        for (int i = 0; i < HeroActions.Length; i++)
        {
            if (HeroActions[i].Id == actionId)
            {
                SelectUnifiedIndex(i);
                return;
            }
        }
        for (int i = 0; i < ListActions.Length; i++)
        {
            if (ListActions[i].Id == actionId)
            {
                SelectUnifiedIndex(HeroActions.Length + i);
                return;
            }
        }
    }

    private void PositionNearAnchor()
    {
        UpdateLayout();
        int pxX, pxY;
        if (_anchorScreenPx is { } pt)
        {
            pxX = (int)Math.Round(pt.X);
            pxY = (int)Math.Round(pt.Y);
        }
        else
        {
            Win32Native.GetCursorPos(out var cur);
            pxX = cur.X;
            pxY = cur.Y;
        }

        var mon = DisplayTopology.GetMonitorInfoForPoint(pxX, pxY);
        var src = PresentationSource.FromVisual(this);
        double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? mon.DpiScaleX;
        double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? mon.DpiScaleY;

        int winW = (int)Math.Ceiling(Math.Max(308, ActualWidth) * dpiX);
        int winH = (int)Math.Ceiling(Math.Max(356, ActualHeight) * dpiY);

        var (cx, cy) = DisplayTopology.ClampIntoWorkArea(pxX - winW / 2, pxY - 28, winW, winH, mon.WorkRect, margin: 8);
        Left = cx / dpiX;
        Top = cy / dpiY;

        // Bloom outward from the cursor side
        double ox = Math.Clamp((pxX - cx) / Math.Max(1.0, winW), 0.15, 0.85);
        double oy = Math.Clamp((pxY - cy) / Math.Max(1.0, winH), 0.08, 0.85);
        MenuShell.RenderTransformOrigin = new System.Windows.Point(ox, oy);
    }

    private void AnimateEntrance()
    {
        if (MotionPolicy.ShouldReduceMotion)
        {
            foreach (var b in _heroButtons) b.Opacity = 1.0;
            foreach (var b in _listButtons) b.Opacity = 1.0;
            return;
        }

        SpringAnimator.Shared.SpringPopIn(MenuShell, fromScale: 0.90, offsetY: 10, config: SpringConfig.FloatingToolbar);

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        for (int i = 0; i < _heroButtons.Count; i++)
        {
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
            {
                BeginTime = TimeSpan.FromMilliseconds(18 * i),
                EasingFunction = easeOut
            };
            _heroButtons[i].BeginAnimation(OpacityProperty, fade);
        }

        var slideEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 };
        for (int i = 0; i < _listButtons.Count; i++)
        {
            var btn = _listButtons[i];
            var delay = TimeSpan.FromMilliseconds(38 + 20 * i);
            btn.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                BeginTime = delay,
                EasingFunction = easeOut
            });
            if (btn.RenderTransform is TransformGroup tg && tg.Children.Count > 1 && tg.Children[1] is TranslateTransform tt)
            {
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(200))
                {
                    BeginTime = delay,
                    EasingFunction = slideEase
                });
            }
        }
    }

    private void TriggerAction(string actionId)
    {
        if (_closing) return;
        _closing = true;
        Close();
        // Flush DWM so the popup menu is completely gone before capturing any screen frame
        Win32Native.DwmFlush();
        Dispatcher.BeginInvoke(() => _onExecute(actionId));
    }

    private void OnOpenHubClick(object sender, RoutedEventArgs e)
    {
        if (_closing) return;
        _closing = true;
        Close();
        _onOpenHub();
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        if (_closing) return;
        _closing = true;
        Close();
        (_onOpenSettings ?? _onOpenHub)();
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => Dismiss();

    private void Dismiss()
    {
        if (_closing || !IsLoaded) return;
        _closing = true;

        if (MotionPolicy.ShouldReduceMotion)
        {
            Dispatcher.BeginInvoke(() => { try { Close(); } catch { } });
            return;
        }

        SpringAnimator.Shared.SpringPopOut(
            MenuShell,
            onComplete: () => { try { Close(); } catch { } },
            toScale: 0.93,
            offsetY: 6);
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Dismiss();
            return;
        }

        int total = HeroActions.Length + ListActions.Length;
        if (e.Key == Key.Down)
        {
            SelectUnifiedIndex(_selectedIndex < 0 ? HeroActions.Length : (_selectedIndex + 1) % total);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up)
        {
            SelectUnifiedIndex(_selectedIndex <= 0 ? total - 1 : _selectedIndex - 1);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Right && _selectedIndex >= 0 && _selectedIndex < HeroActions.Length)
        {
            SelectUnifiedIndex((_selectedIndex + 1) % HeroActions.Length);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Left && _selectedIndex >= 0 && _selectedIndex < HeroActions.Length)
        {
            SelectUnifiedIndex((_selectedIndex - 1 + HeroActions.Length) % HeroActions.Length);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Enter or Key.Space && _selectedIndex >= 0)
        {
            string chosen = _selectedIndex < HeroActions.Length
                ? HeroActions[_selectedIndex].Id
                : ListActions[_selectedIndex - HeroActions.Length].Id;
            TriggerAction(chosen);
            e.Handled = true;
            return;
        }

        string id = e.Key switch
        {
            Key.S => "Region",
            Key.W => "Window",
            Key.F => "Fullscreen",
            Key.L => "Scroll",
            Key.R => "RecordMp4",
            Key.G => "RecordGif",
            Key.O => "Ocr",
            Key.M => "Ruler",
            Key.C => "ColorPicker",
            Key.I => "OpenFile",
            Key.H => "Hub",
            _ => ""
        };
        if (id == "Hub") OnOpenHubClick(sender, e);
        else if (!string.IsNullOrEmpty(id)) TriggerAction(id);
    }
}
