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
    string Group); // "Capture" | "Record" | "Utility"

/// <summary>
/// Signature floating Quick Menu organized into Capture, Record (distinct coral-red accent),
/// and Utilities groups — pure WPF transparency with BackdropKind.None so zero DWM glass square renders.
/// </summary>
public partial class QuickActionMenuWindow : Window
{
    private static readonly QuickMenuAction[] AllActions =
    [
        new("Region", "Region", "S", "Capture an area", "Glyph.Region", "Capture"),
        new("Window", "Window", "W", "Capture a window", "Glyph.Window", "Capture"),
        new("Fullscreen", "Full", "F", "Entire screen", "Glyph.Fullscreen", "Capture"),
        new("Scroll", "Scroll", "L", "Scrolling page", "Glyph.Scroll", "Capture"),
        new("RecordMp4", "Video", "R", "Record MP4 (video only)", "Glyph.Record", "Record"),
        new("RecordGif", "GIF", "G", "Record animated loop", "Glyph.Gif", "Record"),
        new("Ocr", "Extract text", "O", "Copy text offline", "Glyph.Ocr", "Utility"),
        new("ColorPicker", "Colour picker", "C", "Sample any pixel", "Glyph.Picker", "Utility"),
        new("Ruler", "Ruler", "M", "Measure on screen", "Glyph.Ruler", "Utility"),
        new("OpenFile", "Open file", "I", "Edit a local image", "Glyph.OpenFile", "Utility")
    ];

    private readonly AppSettings _settings;
    private readonly Action<string> _onExecute;
    private readonly Action _onOpenHub;
    private readonly Action? _onOpenSettings;
    private readonly System.Windows.Point? _anchorScreenPx;
    private readonly List<Button> _allButtons = [];

    private int _selectedIndex = -1;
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

        BuildGroups();

        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.None, _settings, excludeFromCapture: true);
            PositionNearAnchor();
            AnimateEntrance();
            Activate();
            Focus();
        };
    }

    private void BuildGroups()
    {
        HeroStrip.Children.Clear();
        RecordStrip.Children.Clear();
        UtilitiesGrid.Children.Clear();
        _allButtons.Clear();

        for (int i = 0; i < AllActions.Length; i++)
        {
            var act = AllActions[i];
            int idx = i;
            Button btn;

            if (act.Group == "Capture")
            {
                bool isPrimary = act.Id == "Region";
                btn = new Button
                {
                    Style = (Style)FindResource("QmTile"),
                    Margin = new Thickness(i == 0 ? 0 : 2, 0, i == 3 ? 0 : 2, 0),
                    ToolTip = $"{act.Hint} ({act.KeyHint})"
                };
                if (isPrimary)
                {
                    btn.SetResourceReference(BackgroundProperty, "Brush.SurfaceSelected");
                    btn.SetResourceReference(BorderBrushProperty, "Brush.Accent");
                }
                var sp = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
                var glyph = new TextBlock
                {
                    Text = (string)FindResource(act.GlyphKey),
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Icons"),
                    FontSize = 16,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                glyph.SetResourceReference(TextBlock.ForegroundProperty, isPrimary ? "Brush.Accent" : "Brush.TextPrimary");
                sp.Children.Add(glyph);
                var lbl = new TextBlock
                {
                    Text = act.Label,
                    FontSize = 11.5,
                    FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Medium,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, isPrimary ? "Brush.Accent" : "Brush.TextPrimary");
                sp.Children.Add(lbl);
                btn.Content = sp;
                HeroStrip.Children.Add(btn);
            }
            else if (act.Group == "Record")
            {
                btn = new Button
                {
                    Style = (Style)FindResource("QmCompactItem"),
                    Margin = new Thickness(0, 0, 4, 0),
                    ToolTip = $"{act.Hint} ({act.KeyHint})"
                };
                btn.SetResourceReference(BackgroundProperty, "Brush.RecordingTint");
                var sp = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                var glyph = new TextBlock
                {
                    Text = (string)FindResource(act.GlyphKey),
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Icons"),
                    FontSize = 13.5,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Recording");
                sp.Children.Add(glyph);
                var lbl = new TextBlock { Text = act.Label, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
                sp.Children.Add(lbl);
                btn.Content = sp;
                RecordStrip.Children.Add(btn);
            }
            else
            {
                btn = new Button
                {
                    Style = (Style)FindResource("QmCompactItem"),
                    Margin = new Thickness(0, 0, 4, 4),
                    ToolTip = $"{act.Hint} ({act.KeyHint})"
                };
                var sp = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                var glyph = new TextBlock
                {
                    Text = (string)FindResource(act.GlyphKey),
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Icons"),
                    FontSize = 13,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");
                sp.Children.Add(glyph);
                var lbl = new TextBlock { Text = act.Label, FontSize = 12, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
                sp.Children.Add(lbl);
                btn.Content = sp;
                UtilitiesGrid.Children.Add(btn);
            }

            System.Windows.Automation.AutomationProperties.SetName(btn, $"{act.Label} ({act.Hint})");
            btn.MouseEnter += (_, _) => SelectIndex(idx);
            btn.MouseLeave += (_, _) => { if (_selectedIndex == idx) ClearSelection(); };
            btn.Click += (_, _) => TriggerAction(act.Id);
            _allButtons.Add(btn);
        }
    }

    private void SelectIndex(int index)
    {
        _selectedIndex = index;
        for (int i = 0; i < _allButtons.Count; i++)
        {
            var act = AllActions[i];
            var btn = _allButtons[i];
            bool active = i == index;
            if (active)
            {
                btn.SetResourceReference(BackgroundProperty, act.Group == "Record" ? "Brush.RecordingTint" : "Brush.SurfaceHover");
                btn.SetResourceReference(BorderBrushProperty, act.Group == "Record" ? "Brush.Recording" : "Brush.Accent");
            }
            else if (act.Id == "Region")
            {
                btn.SetResourceReference(BackgroundProperty, "Brush.SurfaceSelected");
                btn.SetResourceReference(BorderBrushProperty, "Brush.Accent");
            }
            else if (act.Group == "Record")
            {
                btn.SetResourceReference(BackgroundProperty, "Brush.RecordingTint");
                btn.BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
            else
            {
                btn.Background = System.Windows.Media.Brushes.Transparent;
                btn.BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
        }
        var sel = AllActions[index];
        DynamicHintText.Text = $"{sel.Hint} · {sel.KeyHint}";
    }

    private void ClearSelection()
    {
        _selectedIndex = -1;
        for (int i = 0; i < _allButtons.Count; i++)
        {
            var act = AllActions[i];
            if (act.Id == "Region")
            {
                _allButtons[i].SetResourceReference(BackgroundProperty, "Brush.SurfaceSelected");
                _allButtons[i].SetResourceReference(BorderBrushProperty, "Brush.Accent");
            }
            else if (act.Group == "Record")
            {
                _allButtons[i].SetResourceReference(BackgroundProperty, "Brush.RecordingTint");
                _allButtons[i].BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
            else
            {
                _allButtons[i].Background = System.Windows.Media.Brushes.Transparent;
                _allButtons[i].BorderBrush = System.Windows.Media.Brushes.Transparent;
            }
        }
        DynamicHintText.Text = "Ready";
    }

    internal void HighlightActionForPreview(string actionId)
    {
        for (int i = 0; i < AllActions.Length; i++)
        {
            if (AllActions[i].Id == actionId) { SelectIndex(i); return; }
        }
    }

    private void PositionNearAnchor()
    {
        UpdateLayout();
        int pxX, pxY;
        if (_anchorScreenPx is { } pt) { pxX = (int)Math.Round(pt.X); pxY = (int)Math.Round(pt.Y); }
        else { Win32Native.GetCursorPos(out var cur); pxX = cur.X; pxY = cur.Y; }

        var mon = DisplayTopology.GetMonitorInfoForPoint(pxX, pxY);
        var src = PresentationSource.FromVisual(this);
        double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? mon.DpiScaleX;
        double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? mon.DpiScaleY;
        int winW = (int)Math.Ceiling(Math.Max(320, ActualWidth) * dpiX);
        int winH = (int)Math.Ceiling(Math.Max(300, ActualHeight) * dpiY);
        var (cx, cy) = DisplayTopology.ClampIntoWorkArea(pxX - winW / 2, pxY - 28, winW, winH, mon.WorkRect, margin: 8);
        Left = cx / dpiX;
        Top = cy / dpiY;
    }

    private void AnimateEntrance()
    {
        if (MotionPolicy.ShouldReduceMotion) return;
        SpringAnimator.Shared.SpringPopIn(MenuShell, fromScale: 0.94, offsetY: 8, config: SpringConfig.Snappy);
    }

    private void TriggerAction(string actionId)
    {
        if (_closing) return;
        _closing = true;
        Close();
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
        if (MotionPolicy.ShouldReduceMotion) { Dispatcher.BeginInvoke(() => { try { Close(); } catch { } }); return; }
        SpringAnimator.Shared.SpringPopOut(MenuShell, onComplete: () => { try { Close(); } catch { } }, toScale: 0.95, offsetY: 5);
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Dismiss(); return; }
        int total = AllActions.Length;
        if (e.Key is Key.Down or Key.Right) { SelectIndex(_selectedIndex < 0 ? 0 : (_selectedIndex + 1) % total); e.Handled = true; return; }
        if (e.Key is Key.Up or Key.Left) { SelectIndex(_selectedIndex <= 0 ? total - 1 : _selectedIndex - 1); e.Handled = true; return; }
        if (e.Key is Key.Enter or Key.Space && _selectedIndex >= 0) { TriggerAction(AllActions[_selectedIndex].Id); e.Handled = true; return; }

        string id = e.Key switch
        {
            Key.S => "Region", Key.W => "Window", Key.F => "Fullscreen", Key.L => "Scroll",
            Key.R => "RecordMp4", Key.G => "RecordGif", Key.O => "Ocr",
            Key.M => "Ruler", Key.C => "ColorPicker", Key.I => "OpenFile", Key.H => "Hub", _ => ""
        };
        if (id == "Hub") OnOpenHubClick(sender, e);
        else if (!string.IsNullOrEmpty(id)) TriggerAction(id);
    }

    internal static int TestActionCount => AllActions.Length;
    internal void TestSelectIndex(int idx) => SelectIndex(idx);
    internal string TestDynamicHint => DynamicHintText.Text;
}
