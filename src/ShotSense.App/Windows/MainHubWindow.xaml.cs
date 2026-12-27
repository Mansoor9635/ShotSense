using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Media;
using ShotSense.Core.Ocr;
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
        ("TogglePinClickThrough", "Unlock pins")
    ];

    private readonly AppSettings _settings;
    private readonly Func<string> _getBackendName;
    private readonly Action<CaptureMode> _triggerCapture;
    private readonly Action _triggerFullscreen;
    private readonly Action _triggerRuler;
    private readonly Action _triggerPicker;
    private readonly Action _restoreLastCapture;
    private readonly Func<Task<UpdateCheckResult>> _checkForUpdates;
    private readonly Func<UpdateReleaseInfo, IProgress<double>, Task> _downloadAndInstallUpdate;
    private readonly Action<string> _openRecent;
    private readonly Action<string> _pinRecent;
    private readonly Action<string> _copyRecent;
    private readonly Action<string> _deleteRecent;
    private readonly Action _onSettingsSaved;
    private readonly Dictionary<string, TextBox> _hotkeyBoxes = new(StringComparer.OrdinalIgnoreCase);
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
        Func<Task<UpdateCheckResult>> checkForUpdates,
        Func<UpdateReleaseInfo, IProgress<double>, Task> downloadAndInstallUpdate,
        Action<string> openRecent,
        Action<string> pinRecent,
        Action<string> copyRecent,
        Action<string> deleteRecent,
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
        _checkForUpdates = checkForUpdates;
        _downloadAndInstallUpdate = downloadAndInstallUpdate;
        _openRecent = openRecent;
        _pinRecent = pinRecent;
        _copyRecent = copyRecent;
        _deleteRecent = deleteRecent;
        _onSettingsSaved = onSettingsSaved;

        BuildHotkeyInputs();
        LoadSettingsUi();
        HighlightActiveTab(isCapture: true);
        UpdateHeaderSubtitle();
        RefreshRecoveryBanner();

        foreach (var tile in new[] { TileRegion, TileWindow, TileFullscreen, TileScroll, TileRecordMp4, TileRecordGif, TileOcr, TileRuler, TilePicker })
            SpringAnimator.Shared.AttachHoverSpring(tile, 1.022);

        Loaded += (_, _) => WindowBackdropService.Apply(this, BackdropKind.Mica, _settings, excludeFromCapture: true);
        ThemeService.ThemeChanged += () => Dispatcher.BeginInvoke(() =>
        {
            WindowBackdropService.Apply(this, BackdropKind.Mica, _settings, excludeFromCapture: true);
            UpdateHeaderSubtitle();
        });
    }

    public void SetStatus(string text) => Dispatcher.BeginInvoke(() => FooterStatusText.Text = text);

    public void RefreshRecoveryBanner()
    {
        Dispatcher.BeginInvoke(() =>
        {
            bool has = CaptureRecoveryStore.HasRecoverableCapture;
            RecoveryBanner.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (has && CaptureRecoveryStore.TryLoadLast() is { } rec)
                RecoveryText.Text = $"Recover last capture ({rec.Meta.Label} · {rec.Meta.CapturedAtUtc.ToLocalTime():HH:mm})";
        });
    }

    private void UpdateHeaderSubtitle()
    {
        string capLabel = _settings.ActiveCaptureProfile.ForceGdi
            ? "GDI BitBlt"
            : (_getBackendName().Contains("DXGI") ? "DXGI D3D11" : "GDI");
        SubtitleStatus.Text = $"{capLabel} · {_settings.ActiveImageProfile.ShortLabel} · MP4 {_settings.ActiveMp4Profile.ShortLabel} · {GlassCapabilityService.GetStatusSummary(_settings)}";
        GlassStatusHint.Text = $"Active rendering mode: {GlassCapabilityService.GetStatusSummary(_settings)}";

        DescFullscreen.Text = $"All monitors, {_settings.ActiveImageProfile.ShortLabel}";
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
                if (entry.Kind is "PNG" or "JPG" or "TIF" or "BMP")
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
            var row = new Grid { Margin = new Thickness(0, 0, 12, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });

            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var box = new TextBox
            {
                Style = (Style)FindResource("StudioTextBox"),
                IsReadOnly = true,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 11,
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
            ChkCopyAutoSave.IsChecked = _settings.CopyAutoSaves;
            ChkAutoCopy.IsChecked = _settings.AutoCopyToClipboard;
            ChkExcludeUi.IsChecked = _settings.ExcludeOwnUiFromCapture;
            ChkPreserveDpi.IsChecked = _settings.PreserveDpiMetadata;
            ChkStartup.IsChecked = StartupRegistrationService.IsRegistered() || _settings.LaunchAtStartup;
            ChkMinimizeToTray.IsChecked = _settings.MinimizeToTrayOnClose;
            ChkIncludeCursor.IsChecked = _settings.IncludeCursorInRecordings;
            ChkGifDither.IsChecked = _settings.EnableGifDithering;

            SelectComboText(ThemeBox, _settings.ThemeMode);
            SelectComboText(GlassModeBox, _settings.GlassMode);
            SelectComboText(MotionModeBox, _settings.MotionMode);
            SelectComboText(DelayBox, _settings.CaptureDelaySeconds.ToString());
            SelectComboText(CountdownBox, _settings.RecordingCountdownSeconds.ToString());

            PopulateQualityCombo(ImageQualityBox, QualityProfiles.Image.Select(p => (p.Id, p.DisplayName)), _settings.ImageQualityPreset);
            PopulateQualityCombo(CaptureQualityBox, QualityProfiles.Capture.Select(p => (p.Id, p.DisplayName)), _settings.CaptureSourcePreset);
            PopulateQualityCombo(Mp4QualityBox, QualityProfiles.Mp4.Select(p => (p.Id, p.DisplayName)), _settings.Mp4QualityPreset);
            PopulateQualityCombo(GifQualityBox, QualityProfiles.Gif.Select(p => (p.Id, p.DisplayName)), _settings.GifQualityPreset);
            PopulateQualityCombo(ScrollQualityBox, QualityProfiles.Scroll.Select(p => (p.Id, p.DisplayName)), _settings.ScrollQualityPreset);
            PopulateQualityCombo(OcrQualityBox, QualityProfiles.Ocr.Select(p => (p.Id, p.DisplayName)), _settings.OcrQualityPreset);
            PopulateQualityCombo(RedactDefaultBox, QualityProfiles.Redaction.Select(p => (p.Id, p.DisplayName)), _settings.DefaultBlurMode);
            PopulateQualityCombo(ThumbnailQualityBox, QualityProfiles.Thumbnail.Select(p => (p.Id, p.DisplayName)), _settings.ThumbnailQualityPreset);

            ChkAutoCheckUpdates.IsChecked = _settings.CheckUpdatesOnStartup;
            UpdateRepoBox.Text = _settings.UpdateRepo;
            UpdateVersionText.Text = $"ShotSense v{typeof(MainHubWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.2"}";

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

    private void OnSetAllQualityMaxClick(object sender, RoutedEventArgs e)
    {
        SelectComboTag(ImageQualityBox, QualityProfiles.DefaultImageId);
        SelectComboTag(CaptureQualityBox, QualityProfiles.DefaultCaptureId);
        SelectComboTag(Mp4QualityBox, QualityProfiles.DefaultMp4Id);
        SelectComboTag(GifQualityBox, QualityProfiles.DefaultGifId);
        SelectComboTag(ScrollQualityBox, QualityProfiles.DefaultScrollId);
        SelectComboTag(OcrQualityBox, QualityProfiles.DefaultOcrId);
        SelectComboTag(RedactDefaultBox, QualityProfiles.DefaultRedactionId);
        SelectComboTag(ThumbnailQualityBox, QualityProfiles.DefaultThumbnailId);
        SettingsSavedLabel.Text = "All set to Lossless / Max — click Save preferences to apply.";
    }

    private static void SelectComboText(ComboBox box, string value)
    {
        var match = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase));
        box.SelectedItem = match ?? box.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    private void OnAppearancePreviewChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUi) return;
        if ((ThemeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() is { } mode)
        {
            _settings.ThemeMode = mode;
            ThemeService.Apply(_settings);
        }
    }

    private void HighlightActiveTab(bool isCapture)
    {
        CaptureTabView.Visibility = isCapture ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabView.Visibility = isCapture ? Visibility.Collapsed : Visibility.Visible;

        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var onAccent = (System.Windows.Media.Brush)FindResource("Brush.TextOnAccent");
        var primary = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        TabCaptureBtn.Background = isCapture ? accent : System.Windows.Media.Brushes.Transparent;
        TabSettingsBtn.Background = !isCapture ? accent : System.Windows.Media.Brushes.Transparent;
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
    private void OnRestoreLastCaptureClick(object sender, RoutedEventArgs e) => _restoreLastCapture();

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

    private void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SaveFolderBox.Text))
            _settings.SaveFolder = SaveFolderBox.Text.Trim();

        _settings.ThemeMode = (ThemeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "System";
        _settings.GlassMode = (GlassModeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Auto";
        _settings.MotionMode = (MotionModeBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Auto";
        _settings.PreferredOcrLanguage = (OcrLangBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

        // Apply per-feature quality profiles cleanly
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
