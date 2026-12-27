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

public sealed record QuickMenuAction(string Id, string Label, string KeyHint, string GlyphKey, bool IsDanger = false, bool IsAccent = false);

/// <summary>
/// Live-screen Liquid Glass popup menu summoned at the cursor (Ctrl+Alt+Shift+Q or Floating Bubble)
/// so users can capture, record, OCR, measure, pick colours, or open any file directly over any live app.
/// </summary>
public partial class QuickActionMenuWindow : Window
{
    private static readonly QuickMenuAction[] MenuActions =
    [
        new("Region", "Region", "S", "Glyph.Region", IsAccent: true),
        new("Window", "Window", "W", "Glyph.Window"),
        new("Fullscreen", "Full Screen", "F", "Glyph.Fullscreen"),
        new("Scroll", "Scroll Capture", "L", "Glyph.Scroll"),
        new("RecordMp4", "Record MP4", "R", "Glyph.Record", IsDanger: true),
        new("RecordGif", "Record GIF", "G", "Glyph.Gif"),
        new("Ocr", "OCR Snip", "O", "Glyph.Ocr"),
        new("Ruler", "Ruler & Caliper", "M", "Glyph.Ruler"),
        new("ColorPicker", "Colour Picker", "C", "Glyph.Picker"),
        new("OpenFile", "Open Any File", "I", "Glyph.OpenFile")
    ];

    private readonly AppSettings _settings;
    private readonly Action<string> _onExecute;
    private readonly Action _onOpenHub;
    private readonly System.Windows.Point? _anchorScreenPx;
    private bool _closing;

    public QuickActionMenuWindow(
        AppSettings settings,
        Action<string> onExecute,
        Action onOpenHub,
        System.Windows.Point? anchorScreenPx = null)
    {
        InitializeComponent();
        _settings = settings;
        _onExecute = onExecute;
        _onOpenHub = onOpenHub;
        _anchorScreenPx = anchorScreenPx;

        BuildActionCards();

        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.TransientAcrylic, _settings, excludeFromCapture: true);
            PositionNearAnchor();
            AnimateEntrance();
            Activate();
            Focus();
        };
    }

    private void BuildActionCards()
    {
        ActionsGrid.Children.Clear();
        int idx = 0;
        foreach (var act in MenuActions)
        {
            var btn = new Button
            {
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 9, 10, 9),
                Style = (Style)FindResource("GhostButton"),
                HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
                Tag = act.Id,
                Opacity = MotionPolicy.ShouldReduceMotion ? 1.0 : 0.0
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(9),
                Background = act.IsAccent
                    ? (System.Windows.Media.Brush)FindResource("Brush.Accent")
                    : act.IsDanger
                        ? (System.Windows.Media.Brush)FindResource("Brush.DangerTint")
                        : (System.Windows.Media.Brush)FindResource("Brush.AccentTint"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("Brush.BorderSubtle"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.Child = new TextBlock
            {
                Text = (string)FindResource(act.GlyphKey),
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Icons"),
                FontSize = 15,
                Foreground = act.IsAccent
                    ? (System.Windows.Media.Brush)FindResource("Brush.TextOnAccent")
                    : act.IsDanger
                        ? (System.Windows.Media.Brush)FindResource("Brush.Danger")
                        : (System.Windows.Media.Brush)FindResource("Brush.Accent"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            var lbl = new TextBlock
            {
                Text = act.Label,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 4, 0)
            };
            Grid.SetColumn(lbl, 1);
            row.Children.Add(lbl);

            var key = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1, 5, 1),
                Background = (System.Windows.Media.Brush)FindResource("Brush.InputBg"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("Brush.Border"),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            key.Child = new TextBlock
            {
                Text = act.KeyHint,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 9.5,
                Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextMuted")
            };
            Grid.SetColumn(key, 2);
            row.Children.Add(key);

            btn.Content = row;
            btn.Click += (_, _) => TriggerAction(act.Id);
            SpringAnimator.Shared.AttachHoverSpring(btn, 1.035);

            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(1, 1));
            tg.Children.Add(new TranslateTransform(0, MotionPolicy.ShouldReduceMotion ? 0 : 10));
            btn.RenderTransform = tg;
            btn.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

            ActionsGrid.Children.Add(btn);
            idx++;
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

        int winW = (int)Math.Ceiling(Math.Max(428, ActualWidth) * dpiX);
        int winH = (int)Math.Ceiling(Math.Max(360, ActualHeight) * dpiY);

        var (cx, cy) = DisplayTopology.ClampIntoWorkArea(pxX - winW / 2, pxY - winH / 3, winW, winH, mon.WorkRect, margin: 10);
        Left = cx / dpiX;
        Top = cy / dpiY;
    }

    private void AnimateEntrance()
    {
        if (MotionPolicy.ShouldReduceMotion) return;

        SpringAnimator.Shared.SpringPopIn(MenuShell, fromScale: 0.86, offsetY: 14, config: SpringConfig.FloatingToolbar);

        int i = 0;
        foreach (var btn in ActionsGrid.Children.OfType<Button>())
        {
            var delay = TimeSpan.FromMilliseconds(22 * i);
            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { BeginTime = delay, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            btn.BeginAnimation(OpacityProperty, fade);

            if (btn.RenderTransform is TransformGroup tg && tg.Children.Count > 1 && tg.Children[1] is TranslateTransform tt)
            {
                var slide = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220)) { BeginTime = delay, EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 } };
                tt.BeginAnimation(TranslateTransform.YProperty, slide);
            }
            i++;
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

    private void OnCloseClick(object sender, RoutedEventArgs e) => Dismiss();

    private void OnWindowDeactivated(object? sender, EventArgs e) => Dismiss();

    private void Dismiss()
    {
        if (_closing || !IsLoaded) return;
        _closing = true;
        Dispatcher.BeginInvoke(() => { try { Close(); } catch { } });
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Dismiss();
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
