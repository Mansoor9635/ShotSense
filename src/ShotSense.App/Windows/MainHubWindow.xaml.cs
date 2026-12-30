using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Media;
using ShotSense.Core.Ocr;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;
using ShotSense.Core.Updates;

namespace ShotSense.App.Windows;

public sealed record RecentCaptureEntry(
    string FilePath,
    string Kind, // "PNG" | "JPG" | "MP4" | "GIF"
    DateTime Timestamp,
    BitmapSource? Thumbnail);

public partial class MainHubWindow : Window
{
    private static readonly (string Key, string Label)[] HotkeyRows =
    [
        ("Region", "Region capture"),
        ("Window", "Window capture"),
        ("Fullscreen", "Full screen"),
        ("Scroll", "Scroll capture"),
        ("Ocr", "OCR snip"),
        ("RecordMp4", "Record MP4"),
        ("RecordGif", "Record GIF"),
        ("ColorPicker", "Colour picker"),
        ("Ruler", "Ruler & caliper"),
        ("TogglePinClickThrough", "Unlock pins"),
        ("QuickMenu", "Quick screen menu")
    ];

    private readonly AppSettings _settings;
    private readonly Func<string> _getBackendName;
    private readonly Action<CaptureMode> _triggerCapture;
    private readonly Action _triggerFullscreen;
    private readonly Action _triggerRuler;
    private readonly Action _triggerPicker;
    private readonly Action _restoreLastCapture;
    private readonly Action _onOpenFile;
    private readonly Action<string> _onOpenFilePath;
    private readonly Action _onSummonQuickMenu;
    private readonly Func<Task<UpdateCheckResult>> _checkForUpdates;
    private readonly Func<UpdateReleaseInfo, IProgress<double>, Task> _downloadAndInstallUpdate;
    private readonly Action<string> _openRecent;
    private readonly Action<string> _pinRecent;
    private readonly Action<string> _copyRecent;
    private readonly Action<string> _deleteRecent;
    private readonly Action _onRestoreDeletedFile;
    private readonly Action _onFinalizeDeletedFile;
    private readonly Action _onSettingsSaved;
    private readonly Dictionary<string, TextBox> _hotkeyBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Border Swatch, TextBox HexBox)> _colorEditors = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _deleteUndoTimer;
    private readonly DispatcherTimer _transparencySaveTimer;
    private DateTime _deleteUndoDeadlineUtc;
    private const double UndoDurationMs = 5000.0;
    private string _pendingThemeMode = "System";
    private UpdateReleaseInfo? _pendingUpdate;
    private bool _loadingUi;

    public MainHubWindow(
        AppSettings settings,
        Func<string> getBackendName,
        Action<CaptureMode> triggerCapture,
        Action triggerFullscreen,
        Action triggerRuler,
        Action triggerPicker,
        Action restoreLastCapture,
        Action onOpenFile,
        Action<string> onOpenFilePath,
        Action onSummonQuickMenu,
        Func<Task<UpdateCheckResult>> checkForUpdates,
        Func<UpdateReleaseInfo, IProgress<double>, Task> downloadAndInstallUpdate,
        Action<string> openRecent,
        Action<string> pinRecent,
        Action<string> copyRecent,
        Action<string> deleteRecent,
        Action onRestoreDeletedFile,
        Action onFinalizeDeletedFile,
        Action onSettingsSaved)
    {
        InitializeComponent();

        _settings = settings;
        _getBackendName = getBackendName;
        _triggerCapture = triggerCapture;
        _triggerFullscreen = triggerFullscreen;
        _triggerRuler = triggerRuler;
        _triggerPicker = triggerPicker;
        _restoreLastCapture = restoreLastCapture;
        _onOpenFile = onOpenFile;
        _onOpenFilePath = onOpenFilePath;
        _onSummonQuickMenu = onSummonQuickMenu;
        _checkForUpdates = checkForUpdates;
        _downloadAndInstallUpdate = downloadAndInstallUpdate;
        _openRecent = openRecent;
        _pinRecent = pinRecent;
        _copyRecent = copyRecent;
        _deleteRecent = deleteRecent;
        _onRestoreDeletedFile = onRestoreDeletedFile;
        _onFinalizeDeletedFile = onFinalizeDeletedFile;
        _onSettingsSaved = onSettingsSaved;

        _deleteUndoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _deleteUndoTimer.Tick += OnDeleteUndoCountdownTick;
        _transparencySaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _transparencySaveTimer.Tick += (_, _) =>
        {
            _transparencySaveTimer.Stop();
            _settings.Save();
        };

        BuildHotkeyInputs();
        BuildPaletteSwatchesStrip();
        BuildCustomColorEditors();
        LoadSettingsUi();
        HighlightActiveTab(isCapture: true);
        UpdateHeaderSubtitle();

        foreach (var tile in GetLauncherTiles())
            Attach3DTileTilt(tile);

        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.Mica, _settings, excludeFromCapture: true);
            StartHeroPrismAnimation();
            PlayCaptureCascade();
        };
        Closed += (_, _) =>
        {
            _deleteUndoTimer.Stop();
            if (_transparencySaveTimer.IsEnabled)
            {
                _transparencySaveTimer.Stop();
                _settings.Save();
            }
        };
        ThemeService.ThemeChanged += () => Dispatcher.BeginInvoke(() =>
        {
            _pendingThemeMode = _settings.ThemeMode;
            WindowBackdropService.Apply(this, BackdropKind.Mica, _settings, excludeFromCapture: true);
            UpdateHeaderSubtitle();
            HighlightThemeModeButtons();
            HighlightGlobalQualityPills();
            HighlightActivePaletteChip();
            RefreshTabTextColors();
            bool prev = _loadingUi;
            _loadingUi = true;
            SelectComboTag(PalettePresetBox, _settings.ColorPalettePreset);
            _loadingUi = prev;
            RefreshCustomColorEditorValues();
            StartHeroPrismAnimation();
        });
    }

    private Button[] GetLauncherTiles() =>
        [TileRegion, TileWindow, TileFullscreen, TileScroll, TileRecordMp4, TileRecordGif, TileOcr, TileRuler, TilePicker];

    public void SetStatus(string text) => Dispatcher.BeginInvoke(() => FooterStatusText.Text = text);

    // Restore banner intentionally appears ONLY after a file is deleted (never on routine captures/open).
    public void RefreshRecoveryBanner() { }

    public void ShowDeleteUndoBanner(string fileName)
    {
        Dispatcher.BeginInvoke(() =>
        {
            DeleteUndoText.Text = $"Deleted {fileName}";
            _deleteUndoDeadlineUtc = DateTime.UtcNow.AddMilliseconds(UndoDurationMs);
            DeleteUndoCountdownBar.Maximum = UndoDurationMs;
            DeleteUndoCountdownBar.Value = UndoDurationMs;
            DeleteUndoCountdownText.Text = "5s";
            DeleteUndoBanner.Visibility = Visibility.Visible;
            _deleteUndoTimer.Start();
        });
    }

    public void HideDeleteUndoBanner()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _deleteUndoTimer.Stop();
            DeleteUndoBanner.Visibility = Visibility.Collapsed;
        });
    }

    private void OnDeleteUndoCountdownTick(object? sender, EventArgs e)
    {
        double remaining = (_deleteUndoDeadlineUtc - DateTime.UtcNow).TotalMilliseconds;
        if (remaining <= 0)
        {
            _deleteUndoTimer.Stop();
            DeleteUndoBanner.Visibility = Visibility.Collapsed;
            _onFinalizeDeletedFile();
            return;
        }
        DeleteUndoCountdownBar.Value = remaining;
        DeleteUndoCountdownText.Text = $"{Math.Ceiling(remaining / 1000.0):0}s";
    }

    private void OnRestoreDeletedFileClick(object sender, RoutedEventArgs e)
    {
        _deleteUndoTimer.Stop();
        DeleteUndoBanner.Visibility = Visibility.Collapsed;
        _onRestoreDeletedFile();
    }

    private void OnDismissDeleteUndoClick(object sender, RoutedEventArgs e)
    {
        _deleteUndoTimer.Stop();
        DeleteUndoBanner.Visibility = Visibility.Collapsed;
        _onFinalizeDeletedFile();
    }

    private void UpdateHeaderSubtitle()
    {
        string capLabel = _settings.ActiveCaptureProfile.ForceGdi
            ? "GDI BitBlt"
            : (_getBackendName().Contains("DXGI") ? "DXGI D3D11" : "GDI");
        SubtitleStatus.Text = $"{capLabel} · {_settings.ActiveResolutionProfile.ShortLabel} · {_settings.ActiveImageProfile.ShortLabel} · MP4 {_settings.ActiveMp4Profile.ShortLabel} · {GlassCapabilityService.GetStatusSummary(_settings)}";
        GlassStatusHint.Text = $"Active rendering mode: {GlassCapabilityService.GetStatusSummary(_settings)}";

        DescFullscreen.Text = $"All monitors · {_settings.ActiveResolutionProfile.ShortLabel} · {_settings.ActiveImageProfile.ShortLabel}";
        DescScroll.Text = $"{_settings.ActiveScrollProfile.ShortLabel} · native BGRA";
        DescRecordMp4.Text = $"H.264 · {_settings.ActiveMp4Profile.ShortLabel} (lossy)";
        DescRecordGif.Text = $"{_settings.ActiveGifProfile.ShortLabel} · 8-bit";

        KeyRegion.Text = _settings.GetHotkey("Region");
        KeyWindow.Text = _settings.GetHotkey("Window");
        KeyFullscreen.Text = _settings.GetHotkey("Fullscreen");
        KeyScroll.Text = _settings.GetHotkey("Scroll");
        KeyRecordMp4.Text = _settings.GetHotkey("RecordMp4");
        KeyRecordGif.Text = _settings.GetHotkey("RecordGif");
        KeyOcr.Text = _settings.GetHotkey("Ocr");
        KeyRuler.Text = _settings.GetHotkey("Ruler");
        KeyPicker.Text = _settings.GetHotkey("ColorPicker");
        if (QuickMenuChordBadge is not null)
            QuickMenuChordBadge.Text = $"Active: {_settings.GetHotkey("QuickMenu")}";
    }

    public void RefreshRecentStrip(IReadOnlyList<RecentCaptureEntry> entries)
    {
        Dispatcher.BeginInvoke(() =>
        {
            RecentStripPanel.Children.Clear();
            EmptyHistoryText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var entry in entries)
            {
                var card = new Border
                {
                    Width = 152,
                    Margin = new Thickness(0, 0, 10, 0),
                    Background = (System.Windows.Media.Brush)FindResource("Brush.InputBg"),
                    BorderBrush = (System.Windows.Media.Brush)FindResource("Brush.Border"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(6),
                    Cursor = System.Windows.Input.Cursors.Hand
                };

                var stack = new StackPanel();
                var previewHost = new Border
                {
                    Height = 76,
                    CornerRadius = new CornerRadius(6),
                    Background = (System.Windows.Media.Brush)FindResource("Brush.Canvas"),
                    ClipToBounds = true
                };

                if (entry.Thumbnail is not null)
                {
                    previewHost.Child = new System.Windows.Controls.Image { Source = entry.Thumbnail, Stretch = Stretch.UniformToFill };
                }
                else
                {
                    previewHost.Child = new TextBlock
                    {
                        Text = entry.Kind,
                        Foreground = (System.Windows.Media.Brush)FindResource("Brush.Accent"),
                        FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 14,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }

                previewHost.MouseLeftButtonDown += (_, _) => _openRecent(entry.FilePath);
                stack.Children.Add(previewHost);

                stack.Children.Add(new TextBlock
                {
                    Text = $"{entry.Kind} · {entry.Timestamp:HH:mm:ss}",
                    Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextMuted"),
                    FontSize = 10,
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                    Margin = new Thickness(2, 6, 2, 4)
                });

                var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                if (entry.Kind is "PNG" or "JPG" or "TIF" or "BMP" or "WEBP" or "ICO")
                {
                    actions.Children.Add(MakeMiniAction("Copy", () => _copyRecent(entry.FilePath)));
                    actions.Children.Add(MakeMiniAction("Pin", () => _pinRecent(entry.FilePath)));
                }
                else
                {
                    actions.Children.Add(MakeMiniAction("Open", () => _openRecent(entry.FilePath)));
                }
                actions.Children.Add(MakeMiniAction("Delete", () => _deleteRecent(entry.FilePath)));
                stack.Children.Add(actions);

                card.Child = stack;
                RecentStripPanel.Children.Add(card);
            }
        });
    }

    private Button MakeMiniAction(string text, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 10,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 0),
            Style = (Style)FindResource("GhostButton")
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void BuildHotkeyInputs()
    {
        HotkeysGrid.Children.Clear();
        _hotkeyBoxes.Clear();

        foreach (var (key, label) in HotkeyRows)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 14, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154) });

            var lblBlock = new TextBlock
            {
                Text = label,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            lblBlock.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
            row.Children.Add(lblBlock);

            var box = new TextBox
            {
                Style = (Style)FindResource("StudioTextBox"),
                IsReadOnly = true,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 12.5,
                Padding = new Thickness(8, 6, 8, 6),
                TextAlignment = TextAlignment.Center,
                Tag = key,
                ToolTip = "Click and press a modifier + key combination (e.g. Ctrl+Shift+S)"
            };
            box.PreviewKeyDown += OnHotkeyBoxKeyDown;
            Grid.SetColumn(box, 1);
            row.Children.Add(box);

            _hotkeyBoxes[key] = box;
            HotkeysGrid.Children.Add(row);
        }
    }

    private void OnHotkeyBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not TextBox box) return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return;

        if (key == Key.Back || key == Key.Delete)
        {
            box.Text = string.Empty;
            return;
        }

        var parts = new List<string>();
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (parts.Count == 0 && key is not (>= Key.F1 and <= Key.F24 or Key.Snapshot))
            return;

        parts.Add(key == Key.Snapshot ? "PrtSc" : key.ToString().ToUpperInvariant());
        box.Text = string.Join("+", parts);
    }

    private void LoadSettingsUi()
    {
        _loadingUi = true;
        try
        {
            SaveFolderBox.Text = _settings.SaveFolder;
            ChkFloatingToolbar.IsChecked = _settings.ShowFloatingToolbar;
            ChkQuickBubble.IsChecked = _settings.ShowFloatingQuickBubble;
            ChkCopyAutoSave.IsChecked = _settings.CopyAutoSaves;
            ChkAutoCopy.IsChecked = _settings.AutoCopyToClipboard;
            ChkExcludeUi.IsChecked = _settings.ExcludeOwnUiFromCapture;
            ChkPreserveDpi.IsChecked = _settings.PreserveDpiMetadata;
            ChkStartup.IsChecked = StartupRegistrationService.IsRegistered() || _settings.LaunchAtStartup;
            ChkMinimizeToTray.IsChecked = _settings.MinimizeToTrayOnClose;
            ChkIncludeCursor.IsChecked = _settings.IncludeCursorInRecordings;
            ChkGifDither.IsChecked = _settings.EnableGifDithering;

            _pendingThemeMode = _settings.ThemeMode;
            HighlightThemeModeButtons();
            SelectComboText(GlassModeBox, _settings.GlassMode);
            SelectComboText(MotionModeBox, _settings.MotionMode);
            GlassTransparencySlider.Value = Math.Clamp(_settings.GlassTransparencyPercent, 0, 100);
            UpdateGlassTransparencyLabel(_settings.GlassTransparencyPercent);
            SelectComboText(DelayBox, _settings.CaptureDelaySeconds.ToString());
            SelectComboText(CountdownBox, _settings.RecordingCountdownSeconds.ToString());

            PalettePresetBox.Items.Clear();
            foreach (var preset in ColorPalettePresets.BuiltIn)
                PalettePresetBox.Items.Add(new ComboBoxItem { Content = preset.DisplayName, Tag = preset.Id });
            PalettePresetBox.Items.Add(new ComboBoxItem { Content = "Custom (your own colours)", Tag = ColorPalettePresets.CustomPresetId });
            SelectComboTag(PalettePresetBox, _settings.ColorPalettePreset);
            RefreshCustomColorEditorValues();

            PopulateQualityCombo(ResolutionQualityBox, QualityProfiles.Resolution.Select(p => (p.Id, p.DisplayName)), _settings.CaptureResolutionPreset);
            PopulateQualityCombo(ImageQualityBox, QualityProfiles.Image.Select(p => (p.Id, p.DisplayName)), _settings.ImageQualityPreset);
            HighlightGlobalQualityPills();
            PopulateQualityCombo(CaptureQualityBox, QualityProfiles.Capture.Select(p => (p.Id, p.DisplayName)), _settings.CaptureSourcePreset);
            PopulateQualityCombo(Mp4QualityBox, QualityProfiles.Mp4.Select(p => (p.Id, p.DisplayName)), _settings.Mp4QualityPreset);
            PopulateQualityCombo(GifQualityBox, QualityProfiles.Gif.Select(p => (p.Id, p.DisplayName)), _settings.GifQualityPreset);
            PopulateQualityCombo(ScrollQualityBox, QualityProfiles.Scroll.Select(p => (p.Id, p.DisplayName)), _settings.ScrollQualityPreset);
            PopulateQualityCombo(OcrQualityBox, QualityProfiles.Ocr.Select(p => (p.Id, p.DisplayName)), _settings.OcrQualityPreset);
            PopulateQualityCombo(RedactDefaultBox, QualityProfiles.Redaction.Select(p => (p.Id, p.DisplayName)), _settings.DefaultBlurMode);
            PopulateQualityCombo(ThumbnailQualityBox, QualityProfiles.Thumbnail.Select(p => (p.Id, p.DisplayName)), _settings.ThumbnailQualityPreset);

            ChkAutoCheckUpdates.IsChecked = _settings.CheckUpdatesOnStartup;
            UpdateRepoBox.Text = _settings.UpdateRepo;
            UpdateVersionText.Text = $"ShotSense v{typeof(MainHubWindow).Assembly.GetName().Version?.ToString(3) ?? "1.1.0"}";

            OcrLangBox.Items.Clear();
            OcrLangBox.Items.Add(new ComboBoxItem { Content = "Auto", Tag = "" });
            foreach (var lang in OcrService.GetAvailableLanguages())
                OcrLangBox.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Tag });
            var langMatch = OcrLangBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, _settings.PreferredOcrLanguage, StringComparison.OrdinalIgnoreCase));
            OcrLangBox.SelectedItem = langMatch ?? OcrLangBox.Items[0];

            foreach (var (key, box) in _hotkeyBoxes)
                box.Text = _settings.GetHotkey(key);
        }
        finally
        {
            _loadingUi = false;
        }
    }

    private static void PopulateQualityCombo(ComboBox box, IEnumerable<(string Id, string Label)> items, string selectedId)
    {
        box.Items.Clear();
        foreach (var (id, label) in items)
            box.Items.Add(new ComboBoxItem { Content = label, Tag = id });
        var match = box.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, selectedId, StringComparison.OrdinalIgnoreCase));
        box.SelectedItem = match ?? box.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    private static void SelectComboTag(ComboBox box, string tag)
    {
        var match = box.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.OrdinalIgnoreCase));
        box.SelectedItem = match ?? box.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    private void HighlightGlobalQualityPills()
    {
        if (BtnQualityMax is null || BtnQualityBalanced is null || BtnQualityCompact is null) return;
        string active = _settings.GlobalQualityProfileId;
        var accentTint = (System.Windows.Media.Brush)FindResource("Brush.AccentTint");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var surface = (System.Windows.Media.Brush)FindResource("Brush.InputBg");
        var border = (System.Windows.Media.Brush)FindResource("Brush.Border");
        var textPri = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        foreach (var btn in new[] { BtnQualityMax, BtnQualityBalanced, BtnQualityCompact })
        {
            bool isOn = string.Equals(btn.Tag as string, active, StringComparison.OrdinalIgnoreCase);
            btn.Background = isOn ? accentTint : surface;
            btn.BorderBrush = isOn ? accent : border;
            btn.BorderThickness = new Thickness(isOn ? 1.5 : 1);
            if (btn.Content is TextBlock tb)
                tb.Foreground = isOn ? accent : textPri;
        }
        var g = QualityProfiles.GetGlobal(active);
        GlobalQualityDesc.Text = string.Equals(active, QualityProfiles.CustomGlobalId, StringComparison.OrdinalIgnoreCase)
            ? "Custom per-feature settings active. Native 1:1 preserves exact monitor pixels; H.264 MP4, 8-bit GIF89a, and JPEG remain inherently lossy."
            : $"{g.Description} H.264 MP4, 8-bit GIF89a, and JPEG are inherently lossy formats.";
    }

    private void OnGlobalQualityPillClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string profileId) return;
        _settings.ApplyGlobalQualityProfile(profileId);
        _settings.Save();
        _loadingUi = true;
        try
        {
            SelectComboTag(ResolutionQualityBox, _settings.CaptureResolutionPreset);
            SelectComboTag(ImageQualityBox, _settings.ImageQualityPreset);
            SelectComboTag(CaptureQualityBox, _settings.CaptureSourcePreset);
            SelectComboTag(Mp4QualityBox, _settings.Mp4QualityPreset);
            SelectComboTag(GifQualityBox, _settings.GifQualityPreset);
            SelectComboTag(ScrollQualityBox, _settings.ScrollQualityPreset);
            SelectComboTag(OcrQualityBox, _settings.OcrQualityPreset);
            SelectComboTag(RedactDefaultBox, _settings.DefaultBlurMode);
            SelectComboTag(ThumbnailQualityBox, _settings.ThumbnailQualityPreset);
        }
        finally { _loadingUi = false; }
        HighlightGlobalQualityPills();
        UpdateHeaderSubtitle();
        SettingsSavedLabel.Text = $"Applied {QualityProfiles.GetGlobal(profileId).DisplayName}";
    }

    private void OnResolutionPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;
        string id = (ResolutionQualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? QualityProfiles.DefaultResolutionId;
        var profile = QualityProfiles.GetResolution(id);
        _settings.CaptureResolutionPreset = profile.Id;
        if (!string.Equals(profile.Id, QualityProfiles.DefaultResolutionId, StringComparison.OrdinalIgnoreCase))
            _settings.GlobalQualityProfileId = QualityProfiles.CustomGlobalId;
        _settings.Save();
        HighlightGlobalQualityPills();
        UpdateHeaderSubtitle();
        SettingsSavedLabel.Text = $"Capture resolution set to {profile.ShortLabel}";
    }

    private void OnSetAllQualityMaxClick(object sender, RoutedEventArgs e)
    {
        OnGlobalQualityPillClick(BtnQualityMax, e);
    }

    private static void SelectComboText(ComboBox box, string value)
    {
        var match = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase));
        box.SelectedItem = match ?? box.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    private void BuildPaletteSwatchesStrip()
    {
        PaletteSwatchesStrip.Children.Clear();
        foreach (var preset in ColorPalettePresets.BuiltIn)
        {
            var swatchBtn = new Button
            {
                Margin = new Thickness(0, 0, 8, 6),
                Padding = new Thickness(8, 5, 10, 5),
                Style = (Style)FindResource("GhostButton"),
                Tag = preset.Id,
                ToolTip = $"Preview {preset.DisplayName}"
            };

            var sp = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(MakePreviewDot(preset.Dark.Window, 10));
            sp.Children.Add(MakePreviewDot(preset.Dark.Surface, 10));
            sp.Children.Add(MakePreviewDot(preset.Dark.Accent, 12));
            sp.Children.Add(new TextBlock
            {
                Text = preset.DisplayName.Replace(" (Default)", ""),
                FontSize = 12.5,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            swatchBtn.Content = sp;
            swatchBtn.Click += (_, _) =>
            {
                _settings.ColorPalettePreset = preset.Id;
                _loadingUi = true;
                SelectComboTag(PalettePresetBox, preset.Id);
                _loadingUi = false;
                ThemeService.Apply(_settings);
                RefreshCustomColorEditorValues();
                PersistPaletteSettings($"Saved {preset.DisplayName.Replace(" (Default)", "")}");
            };
            PaletteSwatchesStrip.Children.Add(swatchBtn);
        }
    }

    private static Border MakePreviewDot(string hex, double size) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(size / 2),
        Margin = new Thickness(0, 0, 3, 0),
        BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 255, 255, 255)),
        BorderThickness = new Thickness(0.8),
        Background = new SolidColorBrush(FrameBitmapBridge.ParseHexColor(hex, Colors.Teal))
    };

    private void BuildCustomColorEditors()
    {
        CustomColorsGrid.Children.Clear();
        _colorEditors.Clear();

        var roles = ColorPalettePresets.EditableRoles.ToList();
        roles.Add(("Annotation", "Annotation default"));

        foreach (var (role, label) in roles)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 14, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(106) });

            var colorLbl = new TextBlock
            {
                Text = label,
                FontSize = 13.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            colorLbl.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
            row.Children.Add(colorLbl);

            var swatch = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = $"Click to pick {label}"
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "Brush.BorderStrong");
            swatch.MouseLeftButtonDown += (_, _) => OpenColorRolePicker(role, label);
            Grid.SetColumn(swatch, 1);
            row.Children.Add(swatch);

            var hexBox = new TextBox
            {
                Style = (Style)FindResource("StudioTextBox"),
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 12.5,
                Padding = new Thickness(8, 5, 8, 5),
                TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = role,
                ToolTip = $"Enter hex colour (e.g. #14B8A6) for {label}"
            };
            hexBox.TextChanged += OnCustomColorHexChanged;
            hexBox.LostFocus += OnCustomColorHexCommit;
            hexBox.KeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Enter)
                {
                    OnCustomColorHexCommit(hexBox, new RoutedEventArgs());
                    ke.Handled = true;
                }
            };
            Grid.SetColumn(hexBox, 2);
            row.Children.Add(hexBox);

            _colorEditors[role] = (swatch, hexBox);
            CustomColorsGrid.Children.Add(row);
        }
    }

    private void RefreshCustomColorEditorValues()
    {
        if (_colorEditors.Count == 0) return;
        bool prevLoading = _loadingUi;
        _loadingUi = true;
        try
        {
            var effective = _settings.GetActiveColorPalette(ThemeService.IsDarkActive);
            foreach (var (role, (swatch, hexBox)) in _colorEditors)
            {
                string hex = role == "Annotation" ? _settings.DefaultAnnotationColor : effective.GetValue(role);
                swatch.Background = new SolidColorBrush(FrameBitmapBridge.ParseHexColor(hex, Colors.Teal));
                if (!hexBox.IsKeyboardFocused && !string.Equals(hexBox.Text, hex, StringComparison.OrdinalIgnoreCase))
                    hexBox.Text = hex;
            }

            double textContrast = ColorPalettePresets.ContrastRatio(effective.TextPrimary, effective.Window);
            string accText = ColorPalettePresets.PickReadableTextOn(effective.Accent);
            double accContrast = ColorPalettePresets.ContrastRatio(accText, effective.Accent);
            PaletteContrastHint.Text = $"Readability check · Text/Window {textContrast:F1}:1 · Button text/Accent {accContrast:F1}:1" +
                                       (textContrast < 4.5 ? " (low text contrast — consider adjusting)" : " (WCAG AA+ clear)");
        }
        finally
        {
            _loadingUi = prevLoading;
        }
    }

    private void PersistPaletteSettings(string statusText)
    {
        try
        {
            _settings.Save();
            PaletteSavedHint.Text = $"{statusText} · auto-saved";
            SettingsSavedLabel.Text = "Saved";
            SetStatus($"{statusText} · saved automatically.");
        }
        catch (Exception ex)
        {
            PaletteSavedHint.Text = $"Could not save colour settings: {ex.Message}";
        }
    }

    private void OpenColorRolePicker(string role, string label)
    {
        var prevPreset = _settings.ColorPalettePreset;
        var prevCustom = _settings.CustomPalette.Clone();
        var prevAnnotation = _settings.DefaultAnnotationColor;
        var effective = _settings.GetActiveColorPalette(ThemeService.IsDarkActive);
        string originalHex = role == "Annotation" ? _settings.DefaultAnnotationColor : effective.GetValue(role);
        string compareHex = role is "TextPrimary" or "TextSecondary" or "TextMuted" or "Accent" ? effective.Window : effective.TextPrimary;

        void ApplyRoleHex(string hex, bool persist)
        {
            if (role == "Annotation")
            {
                _settings.DefaultAnnotationColor = hex;
            }
            else
            {
                if (!string.Equals(_settings.ColorPalettePreset, ColorPalettePresets.CustomPresetId, StringComparison.OrdinalIgnoreCase))
                {
                    _settings.CustomPalette = effective.Clone();
                    _settings.ColorPalettePreset = ColorPalettePresets.CustomPresetId;
                    _loadingUi = true;
                    SelectComboTag(PalettePresetBox, ColorPalettePresets.CustomPresetId);
                    _loadingUi = false;
                }
                _settings.CustomPalette.SetValue(role, hex);
                ThemeService.Apply(_settings);
            }
            RefreshCustomColorEditorValues();
            if (persist)
                PersistPaletteSettings($"Saved {label} ({hex})");
        }

        var dlg = new ColorPalettePickerDialog(label, originalHex, compareHex, hex => ApplyRoleHex(hex, persist: false)) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            ApplyRoleHex(dlg.SelectedHex, persist: true);
        }
        else
        {
            // Cleanly roll back live preview on Cancel / X / Escape / Alt+F4 so preset never flips to Custom!
            _settings.ColorPalettePreset = prevPreset;
            _settings.CustomPalette = prevCustom;
            _settings.DefaultAnnotationColor = prevAnnotation;
            _loadingUi = true;
            SelectComboTag(PalettePresetBox, prevPreset);
            _loadingUi = false;
            ThemeService.Apply(_settings);
            RefreshCustomColorEditorValues();
        }
    }

    private void OnCustomColorHexChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingUi || sender is not TextBox box || box.Tag is not string role) return;
        string txt = box.Text.Trim();
        // Only auto-apply live while typing once a full 6-digit hex is entered
        if ((txt.Length != 6 && txt.Length != 7) || !ColorPalettePresets.TryParseRgb(txt, out byte r, out byte g, out byte b))
            return;

        ApplyTypedRoleColor(role, $"#{r:X2}{g:X2}{b:X2}");
    }

    private void OnCustomColorHexCommit(object sender, RoutedEventArgs e)
    {
        if (_loadingUi || sender is not TextBox box || box.Tag is not string role) return;
        string txt = box.Text.Trim();
        if (ColorPalettePresets.TryParseRgb(txt, out byte r, out byte g, out byte b))
        {
            string hex = $"#{r:X2}{g:X2}{b:X2}";
            ApplyTypedRoleColor(role, hex);
        }
        else
        {
            // Restore valid colour if invalid partial string was left in the box
            RefreshCustomColorEditorValues();
        }
    }

    private void ApplyTypedRoleColor(string role, string hex)
    {
        if (role == "Annotation")
        {
            _settings.DefaultAnnotationColor = hex;
            if (_colorEditors.TryGetValue(role, out var pair))
                pair.Swatch.Background = new SolidColorBrush(FrameBitmapBridge.ParseHexColor(hex, Colors.Teal));
            PersistPaletteSettings($"Saved Annotation ({hex})");
            return;
        }

        if (!string.Equals(_settings.ColorPalettePreset, ColorPalettePresets.CustomPresetId, StringComparison.OrdinalIgnoreCase))
        {
            _settings.CustomPalette = _settings.GetActiveColorPalette(ThemeService.IsDarkActive).Clone();
            _settings.ColorPalettePreset = ColorPalettePresets.CustomPresetId;
            _loadingUi = true;
            SelectComboTag(PalettePresetBox, ColorPalettePresets.CustomPresetId);
            _loadingUi = false;
        }
        _settings.CustomPalette.SetValue(role, hex);
        ThemeService.Apply(_settings);
        RefreshCustomColorEditorValues();
        PersistPaletteSettings($"Saved {role} ({hex})");
    }

    private void OnPalettePresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;
        if ((PalettePresetBox.SelectedItem as ComboBoxItem)?.Tag is string id)
        {
            _settings.ColorPalettePreset = id;
            ThemeService.Apply(_settings);
            RefreshCustomColorEditorValues();
            string name = id == ColorPalettePresets.CustomPresetId ? "Custom palette" : ColorPalettePresets.GetPreset(id).DisplayName.Replace(" (Default)", "");
            PersistPaletteSettings($"Saved {name}");
        }
    }

    private void OnCopyPresetToCustomClick(object sender, RoutedEventArgs e)
    {
        _settings.CustomPalette = _settings.GetActiveColorPalette(ThemeService.IsDarkActive).Clone();
        _settings.ColorPalettePreset = ColorPalettePresets.CustomPresetId;
        _loadingUi = true;
        SelectComboTag(PalettePresetBox, ColorPalettePresets.CustomPresetId);
        _loadingUi = false;
        ThemeService.Apply(_settings);
        RefreshCustomColorEditorValues();
        PersistPaletteSettings("Custom palette ready — tweak any colour");
    }

    private void OnResetPaletteClick(object sender, RoutedEventArgs e)
    {
        var def = ColorPalettePresets.GetPreset(ColorPalettePresets.DefaultPresetId);
        _settings.ColorPalettePreset = def.Id;
        _settings.CustomPalette = (ThemeService.IsDarkActive ? def.Dark : def.Light).Clone();
        _settings.DefaultAnnotationColor = def.Dark.Accent;
        _loadingUi = true;
        SelectComboTag(PalettePresetBox, def.Id);
        _loadingUi = false;
        ThemeService.Apply(_settings);
        RefreshCustomColorEditorValues();
        PersistPaletteSettings("Reset to Midnight Teal");
    }

    private void StartHeroPrismAnimation()
    {
        if (MotionPolicy.ShouldReduceMotion)
        {
            HeroPrismRotateY.BeginAnimation(AxisAngleRotation3D.AngleProperty, null);
            HeroPrismRotateX.BeginAnimation(AxisAngleRotation3D.AngleProperty, null);
            HeroPrismRotateY.Angle = 32;
            HeroPrismRotateX.Angle = 18;
            return;
        }

        var rotY = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(14)) { RepeatBehavior = RepeatBehavior.Forever };
        var rotX = new DoubleAnimation(14, 28, TimeSpan.FromSeconds(4.5)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        HeroPrismRotateY.BeginAnimation(AxisAngleRotation3D.AngleProperty, rotY);
        HeroPrismRotateX.BeginAnimation(AxisAngleRotation3D.AngleProperty, rotX);
    }

    private void Attach3DTileTilt(Button tile)
    {
        var scale = new ScaleTransform(1, 1);
        var skew = new SkewTransform(0, 0);
        var shift = new TranslateTransform(0, 0);
        var tg = new TransformGroup();
        tg.Children.Add(scale);
        tg.Children.Add(skew);
        tg.Children.Add(shift);
        tile.RenderTransform = tg;
        tile.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

        tile.MouseMove += (_, e) =>
        {
            if (MotionPolicy.ShouldReduceMotion) return;
            var pos = e.GetPosition(tile);
            double nx = (pos.X / Math.Max(1, tile.ActualWidth)) * 2.0 - 1.0;  // -1..1
            double ny = (pos.Y / Math.Max(1, tile.ActualHeight)) * 2.0 - 1.0; // -1..1
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.032, TimeSpan.FromMilliseconds(140)));
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.032, TimeSpan.FromMilliseconds(140)));
            skew.BeginAnimation(SkewTransform.AngleXProperty, new DoubleAnimation(-ny * 2.4, TimeSpan.FromMilliseconds(140)));
            skew.BeginAnimation(SkewTransform.AngleYProperty, new DoubleAnimation(nx * 2.0, TimeSpan.FromMilliseconds(140)));
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-2.5, TimeSpan.FromMilliseconds(140)));
        };
        tile.MouseLeave += (_, _) =>
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            skew.BeginAnimation(SkewTransform.AngleXProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            skew.BeginAnimation(SkewTransform.AngleYProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        };
    }

    private void PlayCaptureCascade()
    {
        if (MotionPolicy.ShouldReduceMotion) return;
        var tiles = GetLauncherTiles();
        for (int i = 0; i < tiles.Length; i++)
        {
            var tile = tiles[i];
            var delay = TimeSpan.FromMilliseconds(28 * i);
            tile.Opacity = 0;
            tile.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
            {
                BeginTime = delay,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            if (tile.RenderTransform is TransformGroup tg && tg.Children.Count > 2 && tg.Children[2] is TranslateTransform tt)
            {
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(280))
                {
                    BeginTime = delay,
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
                });
            }
        }
    }

    private void HighlightThemeModeButtons()
    {
        if (BtnThemeSystem is null || BtnThemeLight is null || BtnThemeDark is null) return;
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var accentTint = (System.Windows.Media.Brush)FindResource("Brush.AccentTint");
        var surface = (System.Windows.Media.Brush)FindResource("Brush.Surface");
        var border = (System.Windows.Media.Brush)FindResource("Brush.Border");
        var pri = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        foreach (var btn in new[] { BtnThemeSystem, BtnThemeLight, BtnThemeDark })
        {
            bool active = string.Equals(btn.Tag as string, _pendingThemeMode, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? accentTint : surface;
            btn.BorderBrush = active ? accent : border;
            btn.BorderThickness = new Thickness(active ? 2 : 1);
            if (btn.Content is StackPanel sp)
            {
                foreach (var tb in sp.Children.OfType<TextBlock>())
                    tb.Foreground = active ? accent : pri;
            }
        }
    }

    private void HighlightActivePaletteChip()
    {
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var border = (System.Windows.Media.Brush)FindResource("Brush.Border");
        foreach (var btn in PaletteSwatchesStrip.Children.OfType<Button>())
        {
            bool active = string.Equals(btn.Tag as string, _settings.ColorPalettePreset, StringComparison.OrdinalIgnoreCase);
            btn.BorderBrush = active ? accent : border;
            btn.BorderThickness = new Thickness(active ? 2 : 1);
        }
    }

    private void OnThemeModePillClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string mode) return;
        _pendingThemeMode = mode;
        HighlightThemeModeButtons();
        ApplyThemeSelection(mode);
    }

    private void OnApplyThemeClick(object sender, RoutedEventArgs e)
    {
        ApplyThemeSelection(_pendingThemeMode);
        SpringAnimator.Shared.SpringPopIn(BtnApplyTheme, 0.9, 0, 0, SpringConfig.Snappy);
    }

    private void ApplyThemeSelection(string mode)
    {
        _settings.ThemeMode = mode;
        bool wantDark = string.Equals(mode, "Dark", StringComparison.OrdinalIgnoreCase)
            ? true
            : string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase)
                ? false
                : ThemeService.SystemPrefersDark;

        string note = $"Applied {mode} theme";
        // Crucial fix: when user is in "Custom" mode and switches Light <-> Dark polarity,
        // transpose neutral surfaces/text to the requested polarity while KEEPING their chosen Accent colour!
        if (string.Equals(_settings.ColorPalettePreset, ColorPalettePresets.CustomPresetId, StringComparison.OrdinalIgnoreCase))
        {
            bool customIsDark = ColorPalettePresets.IsDarkColor(_settings.CustomPalette.Window);
            if (customIsDark != wantDark)
            {
                var def = ColorPalettePresets.GetPreset(ColorPalettePresets.DefaultPresetId);
                var basePal = (wantDark ? def.Dark : def.Light).Clone();
                basePal.Accent = _settings.CustomPalette.Accent;
                basePal.Success = _settings.CustomPalette.Success;
                basePal.Warning = _settings.CustomPalette.Warning;
                basePal.Danger = _settings.CustomPalette.Danger;
                _settings.CustomPalette = basePal;
                note = $"Applied {mode} theme (kept custom accent)";
            }
        }

        ThemeService.Apply(_settings);
        HighlightThemeModeButtons();
        HighlightActivePaletteChip();
        RefreshCustomColorEditorValues();
        PersistPaletteSettings(note);
    }

    private void OnAppearancePreviewChanged(object sender, SelectionChangedEventArgs e) { }

    private void HighlightActiveTab(bool isCapture)
    {
        CaptureTabView.Visibility = isCapture ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabView.Visibility = isCapture ? Visibility.Collapsed : Visibility.Visible;

        double targetX = isCapture ? 0 : 78;
        TabIndicatorTransform.BeginAnimation(TranslateTransform.XProperty, null);
        // Set directly when reducing motion or switching to settings from tests; otherwise use our SpringAnimator directly on X (never leaves a stale WPF clock).
        double fromX = TabIndicatorTransform.X;
        if (MotionPolicy.ShouldReduceMotion || Math.Abs(fromX - targetX) < 0.5)
        {
            TabIndicatorTransform.X = targetX;
        }
        else
        {
            SpringAnimator.Shared.Animate(
                fromX,
                targetX,
                x => TabIndicatorTransform.X = x,
                SpringConfig.Snappy);
        }

        var onAccent = (System.Windows.Media.Brush)FindResource("Brush.TextOnAccent");
        var primary = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        TabCaptureBtn.Background = System.Windows.Media.Brushes.Transparent;
        TabSettingsBtn.Background = System.Windows.Media.Brushes.Transparent;
        if (TabCaptureBtn.Content is TextBlock cTb) cTb.Foreground = isCapture ? onAccent : primary;
        if (TabSettingsBtn.Content is TextBlock sTb) sTb.Foreground = !isCapture ? onAccent : primary;

        if (isCapture) PlayCaptureCascade();
        else
        {
            HighlightThemeModeButtons();
            HighlightActivePaletteChip();
            RefreshCustomColorEditorValues();
        }
        RefreshTabTextColors();
    }

    private void RefreshTabTextColors()
    {
        bool isCapture = CaptureTabView.Visibility == Visibility.Visible;
        var onAccent = (System.Windows.Media.Brush)FindResource("Brush.TextOnAccent");
        var primary = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");
        TabCaptureBtn.Background = System.Windows.Media.Brushes.Transparent;
        TabSettingsBtn.Background = System.Windows.Media.Brushes.Transparent;
        if (TabCaptureBtn.Content is TextBlock cTb) cTb.Foreground = isCapture ? onAccent : primary;
        if (TabSettingsBtn.Content is TextBlock sTb) sTb.Foreground = !isCapture ? onAccent : primary;
    }

    private void OnShowCaptureTab(object sender, RoutedEventArgs e) => HighlightActiveTab(true);
    private void OnShowSettingsTab(object sender, RoutedEventArgs e) => HighlightActiveTab(false);

    private void OnRegionClick(object sender, RoutedEventArgs e) => _triggerCapture(CaptureMode.Region);
    private void OnWindowClick(object sender, RoutedEventArgs e) => _triggerCapture(CaptureMode.Window);
    private void OnFullscreenClick(object sender, RoutedEventArgs e) => _triggerFullscreen();
    private void OnScrollClick(object sender, RoutedEventArgs e) => _triggerCapture(CaptureMode.ScrollRegion);
    private void OnRecordMp4Click(object sender, RoutedEventArgs e) => _triggerCapture(CaptureMode.RecordMp4);
    private void OnRecordGifClick(object sender, RoutedEventArgs e) => _triggerCapture(CaptureMode.RecordGif);
    private void OnOcrClick(object sender, RoutedEventArgs e) => _triggerCapture(CaptureMode.Ocr);
    private void OnRulerClick(object sender, RoutedEventArgs e) => _triggerRuler();
    private void OnPickerClick(object sender, RoutedEventArgs e) => _triggerPicker();
    private void OnOpenFileClick(object sender, RoutedEventArgs e) => _onOpenFile();
    private void OnSummonQuickMenuClick(object sender, RoutedEventArgs e) => _onSummonQuickMenu();

    private void OnQuickBubbleToggled(object sender, RoutedEventArgs e)
    {
        if (_loadingUi) return;
        _settings.ShowFloatingQuickBubble = ChkQuickBubble.IsChecked == true;
        _onSettingsSaved();
    }

    private void OnQuickMenuPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string chord) return;
        _settings.Hotkeys["QuickMenu"] = chord;
        if (_hotkeyBoxes.TryGetValue("QuickMenu", out var box))
            box.Text = chord;
        QuickMenuChordBadge.Text = $"Active: {chord}";
        _onSettingsSaved();
        SettingsSavedLabel.Text = $"Quick Menu shortcut set to {chord}";
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.O)
        {
            e.Handled = true;
            _onOpenFile();
        }
    }

    private void OnWindowDragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            e.Effects = System.Windows.DragDropEffects.Copy;
            DropOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            e.Effects = System.Windows.DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, System.Windows.DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnWindowDrop(object sender, System.Windows.DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
            e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files)
                _onOpenFilePath(file);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_settings.SaveFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", _settings.SaveFolder) { UseShellExecute = true });
    }

    private void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = _settings.SaveFolder,
            Description = "Choose where ShotSense saves screenshots, GIFs, and recordings"
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            SaveFolderBox.Text = dlg.SelectedPath;
    }

    private void OnResetHotkeysClick(object sender, RoutedEventArgs e)
    {
        _settings.Hotkeys = AppSettings.CreateDefaultHotkeys();
        foreach (var (key, box) in _hotkeyBoxes)
            box.Text = _settings.GetHotkey(key);
        SettingsSavedLabel.Text = "Shortcuts reset — click Save preferences to apply.";
    }

    private void OnGlassTransparencyChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingUi) return;
        int pct = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        _settings.GlassTransparencyPercent = pct;
        UpdateGlassTransparencyLabel(pct);
        ThemeService.Apply(_settings);
        _transparencySaveTimer.Stop();
        _transparencySaveTimer.Start();
    }

    private void UpdateGlassTransparencyLabel(int pct)
    {
        GlassTransparencyLabel.Text = pct switch
        {
            0 => "0% · Opaque",
            100 => "100% · Transparent",
            _ => $"{pct}%"
        };
    }

    private void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SaveFolderBox.Text))
            _settings.SaveFolder = SaveFolderBox.Text.Trim();

        _transparencySaveTimer.Stop();
        _settings.GlassTransparencyPercent = Math.Clamp((int)Math.Round(GlassTransparencySlider.Value), 0, 100);

        _settings.ThemeMode = _pendingThemeMode;
        _settings.ColorPalettePreset = (PalettePresetBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? ColorPalettePresets.DefaultPresetId;
        foreach (var (role, (_, hexBox)) in _colorEditors)
        {
            if (ColorPalettePresets.TryParseRgb(hexBox.Text.Trim(), out byte r, out byte g, out byte b))
            {
                string hex = $"#{r:X2}{g:X2}{b:X2}";
                if (role == "Annotation")
                    _settings.DefaultAnnotationColor = hex;
                else if (string.Equals(_settings.ColorPalettePreset, ColorPalettePresets.CustomPresetId, StringComparison.OrdinalIgnoreCase))
                    _settings.CustomPalette.SetValue(role, hex);
            }
        }
        _settings.GlassMode = (GlassModeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Auto";
        _settings.MotionMode = (MotionModeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Auto";
        _settings.PreferredOcrLanguage = (OcrLangBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

        // Apply per-feature quality profiles cleanly
        _settings.CaptureResolutionPreset = QualityProfiles.GetResolution((ResolutionQualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()).Id;
        var imgProfile = QualityProfiles.GetImage((ImageQualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString());
        _settings.ImageQualityPreset = imgProfile.Id;
        _settings.DefaultImageFormat = imgProfile.Format;
        _settings.JpegQuality = imgProfile.JpegQuality;

        _settings.CaptureSourcePreset = QualityProfiles.GetCapture((CaptureQualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()).Id;

        var mp4Profile = QualityProfiles.GetMp4((Mp4QualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString());
        _settings.Mp4QualityPreset = mp4Profile.Id;
        _settings.Mp4Fps = mp4Profile.Fps;
        _settings.Mp4BitrateKbps = mp4Profile.BitrateKbps;

        var gifProfile = QualityProfiles.GetGif((GifQualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString());
        _settings.GifQualityPreset = gifProfile.Id;
        _settings.GifFps = gifProfile.Fps;
        _settings.GifMaxWidth = gifProfile.MaxWidth;

        _settings.ScrollQualityPreset = QualityProfiles.GetScroll((ScrollQualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()).Id;
        _settings.OcrQualityPreset = QualityProfiles.GetOcr((OcrQualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()).Id;
        _settings.ThumbnailQualityPreset = QualityProfiles.GetThumbnail((ThumbnailQualityBox.SelectedItem as ComboBoxItem)?.Tag?.ToString()).Id;

        var redactProfile = QualityProfiles.GetRedaction((RedactDefaultBox.SelectedItem as ComboBoxItem)?.Tag?.ToString());
        _settings.DefaultBlurMode = redactProfile.Mode;
        _settings.DefaultBlurRadius = redactProfile.DefaultRadius;

        _settings.ShowFloatingToolbar = ChkFloatingToolbar.IsChecked == true;
        _settings.ShowFloatingQuickBubble = ChkQuickBubble.IsChecked == true;
        _settings.CopyAutoSaves = ChkCopyAutoSave.IsChecked == true;
        _settings.AutoCopyToClipboard = ChkAutoCopy.IsChecked == true;
        _settings.ExcludeOwnUiFromCapture = ChkExcludeUi.IsChecked == true;
        _settings.PreserveDpiMetadata = ChkPreserveDpi.IsChecked == true;
        _settings.LaunchAtStartup = ChkStartup.IsChecked == true;
        _settings.MinimizeToTrayOnClose = ChkMinimizeToTray.IsChecked == true;
        _settings.IncludeCursorInRecordings = ChkIncludeCursor.IsChecked == true;
        _settings.EnableGifDithering = ChkGifDither.IsChecked == true;
        _settings.CheckUpdatesOnStartup = ChkAutoCheckUpdates.IsChecked == true;
        if (!string.IsNullOrWhiteSpace(UpdateRepoBox.Text))
            _settings.UpdateRepo = UpdateRepoBox.Text.Trim();

        if (int.TryParse((DelayBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out int delay))
            _settings.CaptureDelaySeconds = delay;
        if (int.TryParse((CountdownBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out int countdown))
            _settings.RecordingCountdownSeconds = countdown;

        foreach (var (key, box) in _hotkeyBoxes)
            _settings.Hotkeys[key] = box.Text.Trim();

        StartupRegistrationService.SetRegistered(_settings.LaunchAtStartup);
        ThemeService.Apply(_settings);
        _onSettingsSaved();
        UpdateHeaderSubtitle();
        SettingsSavedLabel.Text = "Saved";
        SetStatus("Preferences saved & hotkeys updated.");
    }

    public void NotifyUpdateAvailable(UpdateCheckResult result)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (result.UpdateAvailable && result.LatestRelease is { } rel)
            {
                _pendingUpdate = rel;
                UpdateBannerText.Text = $"ShotSense v{rel.NormalizedVersion} is ready ({rel.InstallerSizeBytes / 1048576.0:F1} MB)";
                UpdateBanner.Visibility = Visibility.Visible;
                UpdateStatusText.Text = $"Update available: v{rel.NormalizedVersion} — click Install & restart.";
                BtnInstallUpdate.Visibility = Visibility.Visible;
            }
        });
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdates.IsEnabled = false;
        UpdateStatusText.Text = "Checking GitHub Releases...";
        try
        {
            var res = await _checkForUpdates();
            if (res.ErrorMessage is not null)
            {
                UpdateStatusText.Text = $"Check failed: {res.ErrorMessage}";
            }
            else if (res.UpdateAvailable && res.LatestRelease is { } rel)
            {
                NotifyUpdateAvailable(res);
            }
            else
            {
                UpdateStatusText.Text = $"You're up to date (v{res.CurrentVersion}).";
                BtnInstallUpdate.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            BtnCheckUpdates.IsEnabled = true;
        }
    }

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null) return;
        BtnBannerUpdate.IsEnabled = false;
        BtnInstallUpdate.IsEnabled = false;
        UpdateBannerProgress.Visibility = Visibility.Visible;
        UpdateSettingsProgress.Visibility = Visibility.Visible;
        UpdateStatusText.Text = $"Downloading {_pendingUpdate.InstallerAssetName}...";

        var progress = new Progress<double>(p =>
        {
            UpdateBannerProgress.Value = p;
            UpdateSettingsProgress.Value = p;
            UpdateStatusText.Text = $"Downloading update... {p * 100:0}%";
        });

        try
        {
            await _downloadAndInstallUpdate(_pendingUpdate, progress);
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Update failed: {ex.Message}";
            BtnBannerUpdate.IsEnabled = true;
            BtnInstallUpdate.IsEnabled = true;
            UpdateBannerProgress.Visibility = Visibility.Collapsed;
            UpdateSettingsProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e) => DragMove();
    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_settings.MinimizeToTrayOnClose) Hide();
        else System.Windows.Application.Current.Shutdown();
    }
}
