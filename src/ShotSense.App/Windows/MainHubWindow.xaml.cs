using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Diagnostics;
using ShotSense.Core.Effects;
using ShotSense.Core.Library;
using ShotSense.Core.Media;
using ShotSense.Core.Ocr;
using ShotSense.Core.Physics;
using ShotSense.Core.Settings;
using ShotSense.Core.Updates;

namespace ShotSense.App.Windows;

public sealed record RecentCaptureEntry(
    string FilePath,
    string Kind, // "PNG" | "JPG" | "TIF" | "BMP" | "WEBP" | "ICO" | "MP4" | "GIF"
    DateTime Timestamp,
    BitmapSource? Thumbnail,
    long SizeBytes = 0,
    bool Exists = true,
    bool IsExternal = false);

public partial class MainHubWindow : Window
{
    private static readonly string[] NavOrder = ["Home", "Studio", "Library", "Tools", "Settings"];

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
    private readonly List<LibraryItemInfo> _libraryItems = [];
    private readonly HashSet<string> _blockedHotkeyActions = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _deleteUndoTimer;
    private readonly DispatcherTimer _transparencySaveTimer;
    private DateTime _deleteUndoDeadlineUtc;
    private const double UndoDurationMs = 5000.0;
    private string _pendingThemeMode = "System";
    private string _activeNav = "Home";
    private string _libraryCategory = "All";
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
        UpdateHeaderSubtitle();
        RefreshRecoveryBanner();
        UpdateContrastInspector();
        UpdateStorageValidation();
        UpdateAccessibilitySummary();
        SwitchDestination("Home");

        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.Mica, _settings, excludeFromCapture: true);
            _ = RefreshLibraryFromDiskAsync();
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
            HighlightLibraryCategoryChips();
            RefreshTabTextColors();
            bool prev = _loadingUi;
            _loadingUi = true;
            SelectComboTag(PalettePresetBox, _settings.ColorPalettePreset);
            _loadingUi = prev;
            RefreshCustomColorEditorValues();
            UpdateAccessibilitySummary();
        });
    }

    public void SetStatus(string text) => Dispatcher.BeginInvoke(() => FooterStatusText.Text = text);

    public void ReportHotkeyRegistrationIssues(IEnumerable<string> blockedActionKeys)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _blockedHotkeyActions.Clear();
            foreach (var k in blockedActionKeys)
                _blockedHotkeyActions.Add(k);
            UpdateShortcutConflictUi();
        });
    }

    public void NavigateTo(string destination)
    {
        Dispatcher.BeginInvoke(() => SwitchDestination(destination));
    }

    public void RefreshRecoveryBanner()
    {
        Dispatcher.BeginInvoke(() =>
        {
            bool hasRec = CaptureRecoveryStore.HasRecoverableCapture;
            BtnRestoreLastHome.Visibility = hasRec ? Visibility.Visible : Visibility.Collapsed;
            BtnStudioResume.Visibility = hasRec ? Visibility.Visible : Visibility.Collapsed;
            StudioResumeDesc.Text = hasRec
                ? "A recent recovery snapshot is available to reopen at native physical resolution."
                : "Start a capture or open a file to edit at native physical resolution.";
        });
    }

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
        string capShort = _settings.ActiveCaptureProfile.ForceGdi
            ? "GDI"
            : (_getBackendName().Contains("DXGI") ? "DXGI" : "GDI");
        string ver = typeof(MainHubWindow).Assembly.GetName().Version?.ToString(3) ?? "1.2.0";
        HeaderBadgeText.Text = $"{capShort} · {_settings.ActiveResolutionProfile.ShortLabel} · {_settings.ActiveImageProfile.ShortLabel}";
        SubtitleStatus.Text = $"{capShort} · {_settings.ActiveResolutionProfile.ShortLabel} · {_settings.ActiveImageProfile.ShortLabel} · {GlassCapabilityService.GetStatusSummary(_settings)}";
        GlassStatusHint.Text = $"Active rendering mode: {GlassCapabilityService.GetStatusSummary(_settings)}";
        FooterVersionText.Text = $"v{ver} · Offline";

        DescFullscreen.Text = $"All monitors · {_settings.ActiveImageProfile.ShortLabel}";
        DescScroll.Text = $"Scroll Capture ({_settings.ActiveScrollProfile.ShortLabel})";
        DescRecordMp4.Text = $"H.264 · {_settings.ActiveMp4Profile.ShortLabel} (lossy)";
        DescRecordGif.Text = $"Record GIF ({_settings.ActiveGifProfile.ShortLabel})";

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
            // Update Home strip (top 6)
            RecentStripPanel.Children.Clear();
            EmptyHistoryPanel.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var entry in entries.Take(6))
                RecentStripPanel.Children.Add(BuildRecentCard(entry, 166));

            // Update Studio editable images wrap
            StudioRecentWrap.Children.Clear();
            var editable = entries.Where(e => MediaLibraryHelper.IsImageKind(e.Kind) || MediaLibraryHelper.IsGifKind(e.Kind)).Take(8).ToList();
            StudioEmptyText.Visibility = editable.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var entry in editable)
                StudioRecentWrap.Children.Add(BuildRecentCard(entry, 152));

            // Keep Library in sync when new captures/deletes occur
            if (IsLoaded)
                _ = RefreshLibraryFromDiskAsync();
        });
    }

    private Border BuildRecentCard(RecentCaptureEntry entry, double width)
    {
        var card = new Border
        {
            Width = width,
            Margin = new Thickness(0, 0, 10, 6),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(6),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.InputBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");

        var stack = new StackPanel();
        var previewHost = new Border
        {
            Height = 76,
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true
        };
        previewHost.SetResourceReference(Border.BackgroundProperty, "Brush.Canvas");

        if (entry.Thumbnail is not null)
        {
            previewHost.Child = new System.Windows.Controls.Image
            {
                Source = entry.Thumbnail,
                Stretch = Stretch.UniformToFill
            };
        }
        else
        {
            var badge = new TextBlock
            {
                Text = entry.Kind,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            badge.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Accent");
            previewHost.Child = badge;
        }

        previewHost.MouseLeftButtonDown += (_, _) => _openRecent(entry.FilePath);
        stack.Children.Add(previewHost);

        var nameText = new TextBlock
        {
            Text = Path.GetFileName(entry.FilePath),
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = entry.FilePath,
            Margin = new Thickness(2, 5, 2, 1)
        };
        stack.Children.Add(nameText);

        var metaText = new TextBlock
        {
            Text = $"{entry.Kind} · {entry.Timestamp:HH:mm:ss}",
            FontSize = 9.5,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
            Margin = new Thickness(2, 0, 2, 5)
        };
        metaText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        stack.Children.Add(metaText);

        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        if (MediaLibraryHelper.IsImageKind(entry.Kind))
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
        return card;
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

    // ---- LIBRARY (Async off-UI scan + Virtualized ListBox) ----
    private async Task RefreshLibraryFromDiskAsync()
    {
        string saveFolder = _settings.SaveFolder;
        var externals = _settings.OpenedExternalFiles.ToList();

        var scanned = await Task.Run(() =>
        {
            var map = new Dictionary<string, LibraryItemInfo>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (Directory.Exists(saveFolder))
                {
                    foreach (var f in new DirectoryInfo(saveFolder).EnumerateFiles())
                    {
                        if (!MediaLibraryHelper.AllSupportedExtensions.Contains(f.Extension)) continue;
                        map[f.FullName] = new LibraryItemInfo(
                            f.FullName,
                            f.Name,
                            MediaLibraryHelper.NormalizeKind(f.FullName),
                            f.LastWriteTimeUtc,
                            f.Length,
                            true,
                            false);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Library", $"Failed scanning save folder: {ex.Message}");
            }

            foreach (var extPath in externals)
            {
                if (map.ContainsKey(extPath)) continue;
                bool exists = File.Exists(extPath);
                long size = 0;
                DateTime mtime = DateTime.MinValue;
                if (exists)
                {
                    try
                    {
                        var fi = new FileInfo(extPath);
                        size = fi.Length;
                        mtime = fi.LastWriteTimeUtc;
                    }
                    catch { }
                }
                map[extPath] = new LibraryItemInfo(
                    extPath,
                    Path.GetFileName(extPath),
                    MediaLibraryHelper.NormalizeKind(extPath),
                    mtime,
                    size,
                    exists,
                    true);
            }

            return map.Values.ToList();
        });

        _libraryItems.Clear();
        _libraryItems.AddRange(scanned);
        ApplyLibraryFilter();
    }

    private void ApplyLibraryFilter()
    {
        string query = LibrarySearchBox.Text;
        if (LibrarySearchPlaceholder is not null)
            LibrarySearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
        string sort = (LibrarySortBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Newest";
        var filtered = MediaLibraryHelper.FilterAndSort(_libraryItems, query, _libraryCategory, sort);

        long totalBytes = filtered.Where(i => i.Exists).Sum(i => i.SizeBytes);
        LibrarySummaryText.Text = $"{filtered.Count} item{(filtered.Count == 1 ? "" : "s")} · {MediaLibraryHelper.FormatFileSize(totalBytes)}";

        LibraryListBox.Items.Clear();
        foreach (var item in filtered)
            LibraryListBox.Items.Add(BuildLibraryRow(item));

        LibraryEmptyState.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HighlightLibraryCategoryChips();
    }

    private FrameworkElement BuildLibraryRow(LibraryItemInfo item)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var thumbBorder = new Border
        {
            Width = 46,
            Height = 32,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        thumbBorder.SetResourceReference(Border.BackgroundProperty, "Brush.Canvas");
        var kindTxt = new TextBlock
        {
            Text = item.Kind,
            FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        kindTxt.SetResourceReference(TextBlock.ForegroundProperty, item.Exists ? "Brush.Accent" : "Brush.Warning");
        thumbBorder.Child = kindTxt;

        // Decode small thumbnail asynchronously only for existing images
        if (item.Exists && MediaLibraryHelper.IsImageKind(item.Kind))
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.DecodePixelWidth = 112;
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(item.FilePath);
                    bi.EndInit();
                    bi.Freeze();
                    Dispatcher.BeginInvoke(() =>
                    {
                        thumbBorder.Child = new System.Windows.Controls.Image { Source = bi, Stretch = Stretch.UniformToFill };
                    }, DispatcherPriority.Background);
                }
                catch { }
            });
        }
        Grid.SetColumn(thumbBorder, 0);
        grid.Children.Add(thumbBorder);

        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = item.FileName,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 380,
            ToolTip = item.FilePath
        });
        if (!item.Exists)
        {
            var missing = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(8, 0, 0, 0),
                Child = new TextBlock { Text = "Missing", FontSize = 9.5, FontWeight = FontWeights.SemiBold }
            };
            missing.SetResourceReference(Border.BackgroundProperty, "Brush.WarningTint");
            ((TextBlock)missing.Child).SetResourceReference(TextBlock.ForegroundProperty, "Brush.Warning");
            titleRow.Children.Add(missing);
        }
        else if (item.IsExternal)
        {
            var ext = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(8, 0, 0, 0),
                Child = new TextBlock { Text = "External", FontSize = 9.5, FontWeight = FontWeights.Medium }
            };
            ext.SetResourceReference(Border.BackgroundProperty, "Brush.InputBg");
            ((TextBlock)ext.Child).SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            titleRow.Children.Add(ext);
        }
        nameStack.Children.Add(titleRow);
        var pathHint = new TextBlock
        {
            Text = Path.GetDirectoryName(item.FilePath) ?? "",
            FontSize = 10,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 420
        };
        pathHint.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        nameStack.Children.Add(pathHint);
        Grid.SetColumn(nameStack, 1);
        grid.Children.Add(nameStack);

        var sizeTxt = new TextBlock
        {
            Text = item.Exists ? MediaLibraryHelper.FormatFileSize(item.SizeBytes) : "—",
            FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        sizeTxt.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");
        Grid.SetColumn(sizeTxt, 2);
        grid.Children.Add(sizeTxt);

        var dateTxt = new TextBlock
        {
            Text = item.LastWriteUtc == DateTime.MinValue ? "—" : item.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        dateTxt.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        Grid.SetColumn(dateTxt, 3);
        grid.Children.Add(dateTxt);

        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (item.Exists)
        {
            actions.Children.Add(MakeMiniAction("Open", () => _openRecent(item.FilePath)));
            if (MediaLibraryHelper.IsImageKind(item.Kind))
            {
                actions.Children.Add(MakeMiniAction("Copy", () => _copyRecent(item.FilePath)));
                actions.Children.Add(MakeMiniAction("Pin", () => _pinRecent(item.FilePath)));
            }
            actions.Children.Add(MakeMiniAction("Reveal", () => RevealInExplorer(item.FilePath)));
        }
        actions.Children.Add(MakeMiniAction("Delete", () => _deleteRecent(item.FilePath)));
        Grid.SetColumn(actions, 4);
        grid.Children.Add(actions);

        grid.Tag = item.FilePath;
        return grid;
    }

    private void RevealInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void OnLibraryFilterChanged(object sender, EventArgs e)
    {
        if (_loadingUi || LibraryListBox is null) return;
        ApplyLibraryFilter();
    }

    private void OnLibraryCategoryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string cat) return;
        _libraryCategory = cat;
        ApplyLibraryFilter();
    }

    private void HighlightLibraryCategoryChips()
    {
        if (LibraryFilterPanel is null) return;
        var accentTint = (System.Windows.Media.Brush)FindResource("Brush.AccentTint");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var surface = (System.Windows.Media.Brush)FindResource("Brush.Surface");
        var border = (System.Windows.Media.Brush)FindResource("Brush.Border");
        var textPri = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        foreach (var btn in LibraryFilterPanel.Children.OfType<Button>())
        {
            bool active = string.Equals(btn.Tag as string, _libraryCategory, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? accentTint : surface;
            btn.BorderBrush = active ? accent : border;
            btn.Foreground = active ? accent : textPri;
        }
    }

    private async void OnRefreshLibraryClick(object sender, RoutedEventArgs e) => await RefreshLibraryFromDiskAsync();

    private void OnLibraryItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LibraryListBox.SelectedItem is FrameworkElement fe && fe.Tag is string path && File.Exists(path))
            _openRecent(path);
    }

    // ---- CONTRAST INSPECTOR (Unrounded WCAG 2.1) ----
    private void UpdateContrastInspector()
    {
        if (ContrastFgBox is null || ContrastBgBox is null || ContrastFgSwatch is null || ContrastBgSwatch is null ||
            ContrastPreviewCard is null || ContrastSampleLarge is null || ContrastSampleBody is null ||
            ContrastRatioBig is null || ContrastErrorHint is null ||
            BadgeAaNormal is null || BadgeAaaNormal is null || BadgeAaLarge is null || BadgeAaaLarge is null)
            return;
        string fgRaw = ContrastFgBox.Text.Trim();
        string bgRaw = ContrastBgBox.Text.Trim();

        bool fgOk = ColorPalettePresets.TryParseRgb(fgRaw, out byte fr, out byte fg, out byte fb);
        bool bgOk = ColorPalettePresets.TryParseRgb(bgRaw, out byte br, out byte bg, out byte bb);

        if (!fgOk || !bgOk)
        {
            ContrastErrorHint.Text = !fgOk && !bgOk
                ? "Enter valid 3- or 6-digit hex colours for foreground and background."
                : (!fgOk ? "Foreground must be a valid hex colour (e.g. #FFFFFF)." : "Background must be a valid hex colour (e.g. #111419).");
            ContrastErrorHint.Visibility = Visibility.Visible;
            return;
        }

        ContrastErrorHint.Visibility = Visibility.Collapsed;
        var fgCol = System.Windows.Media.Color.FromRgb(fr, fg, fb);
        var bgCol = System.Windows.Media.Color.FromRgb(br, bg, bb);
        string fgHex = $"#{fr:X2}{fg:X2}{fb:X2}";
        string bgHex = $"#{br:X2}{bg:X2}{bb:X2}";

        ContrastFgSwatch.Background = new SolidColorBrush(fgCol);
        ContrastBgSwatch.Background = new SolidColorBrush(bgCol);
        ContrastPreviewCard.Background = new SolidColorBrush(bgCol);
        ContrastSampleLarge.Foreground = new SolidColorBrush(fgCol);
        ContrastSampleBody.Foreground = new SolidColorBrush(fgCol);

        // Evaluate strictly using unrounded floating-point ratio!
        double ratio = new ColorInfo(fr, fg, fb).ContrastRatio(new ColorInfo(br, bg, bb));
        ContrastRatioBig.Text = $"{ratio:F2} : 1";

        SetContrastBadge(BadgeAaNormal, TextAaNormal, ratio >= 4.5);
        SetContrastBadge(BadgeAaaNormal, TextAaaNormal, ratio >= 7.0);
        SetContrastBadge(BadgeAaLarge, TextAaLarge, ratio >= 3.0);
        SetContrastBadge(BadgeAaaLarge, TextAaaLarge, ratio >= 4.5);
    }

    private void SetContrastBadge(Border badge, TextBlock label, bool pass)
    {
        badge.SetResourceReference(Border.BackgroundProperty, pass ? "Brush.SuccessTint" : "Brush.DangerTint");
        badge.SetResourceReference(Border.BorderBrushProperty, pass ? "Brush.Success" : "Brush.Danger");
        badge.BorderThickness = new Thickness(1);
        label.Text = pass ? "PASS" : "FAIL";
        label.SetResourceReference(TextBlock.ForegroundProperty, pass ? "Brush.Success" : "Brush.Danger");
    }

    private void OnContrastInputChanged(object sender, TextChangedEventArgs e) => UpdateContrastInspector();

    private void OnSwapContrastColorsClick(object sender, RoutedEventArgs e)
    {
        string tmp = ContrastFgBox.Text;
        ContrastFgBox.Text = ContrastBgBox.Text;
        ContrastBgBox.Text = tmp;
    }

    private void OnCopyContrastFgClick(object sender, RoutedEventArgs e)
    {
        if (ColorPalettePresets.TryParseRgb(ContrastFgBox.Text, out byte r, out byte g, out byte b))
        {
            System.Windows.Clipboard.SetText($"#{r:X2}{g:X2}{b:X2}");
            SetStatus($"Copied foreground #{r:X2}{g:X2}{b:X2}");
        }
    }

    private void OnCopyContrastBgClick(object sender, RoutedEventArgs e)
    {
        if (ColorPalettePresets.TryParseRgb(ContrastBgBox.Text, out byte r, out byte g, out byte b))
        {
            System.Windows.Clipboard.SetText($"#{r:X2}{g:X2}{b:X2}");
            SetStatus($"Copied background #{r:X2}{g:X2}{b:X2}");
        }
    }

    // ---- SHORTCUT CONFLICT DETECTION ----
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
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            lblBlock.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
            row.Children.Add(lblBlock);

            var box = new TextBox
            {
                Style = (Style)FindResource("StudioTextBox"),
                IsReadOnly = true,
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 12,
                Padding = new Thickness(8, 5, 8, 5),
                TextAlignment = TextAlignment.Center,
                Tag = key,
                ToolTip = "Click and press a modifier + key combination (e.g. Ctrl+Alt+Shift+S)"
            };
            box.PreviewKeyDown += OnHotkeyBoxKeyDown;
            Grid.SetColumn(box, 1);
            row.Children.Add(box);

            _hotkeyBoxes[key] = box;
            HotkeysGrid.Children.Add(row);
        }
    }

    private void UpdateShortcutConflictUi()
    {
        var current = _hotkeyBoxes.ToDictionary(kv => kv.Key, kv => kv.Value.Text.Trim(), StringComparer.OrdinalIgnoreCase);
        var dupes = DisplayTopology.FindHotkeyConflicts(current);
        var dupeActions = dupes.SelectMany(d => d.Actions).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, box) in _hotkeyBoxes)
        {
            bool clash = dupeActions.Contains(key) || _blockedHotkeyActions.Contains(key);
            box.SetResourceReference(BorderBrushProperty, clash ? "Brush.Warning" : "Brush.Border");
        }

        var msgs = new List<string>();
        foreach (var (chord, actions) in dupes)
            msgs.Add($"Duplicate \"{chord}\" assigned to {string.Join(", ", actions)}.");
        if (_blockedHotkeyActions.Count > 0)
            msgs.Add($"In use by another app or Windows: {string.Join(", ", _blockedHotkeyActions)}.");

        if (msgs.Count > 0)
        {
            ShortcutConflictText.Text = string.Join(" ", msgs);
            ShortcutConflictBanner.Visibility = Visibility.Visible;
        }
        else
        {
            ShortcutConflictBanner.Visibility = Visibility.Collapsed;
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
            UpdateShortcutConflictUi();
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
        UpdateShortcutConflictUi();
    }

    // ---- STORAGE VALIDATION ----
    private void UpdateStorageValidation()
    {
        if (SaveFolderBox is null || StorageStatusText is null || FilePrefixBox is null || FileNamePreviewText is null) return;
        bool ok = DisplayTopology.ValidateSaveFolder(SaveFolderBox.Text, out string? err, out long? freeBytes);
        if (!ok)
        {
            StorageStatusText.Text = $"Invalid folder: {err}";
            StorageStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger");
        }
        else
        {
            string space = freeBytes.HasValue ? $" · {MediaLibraryHelper.FormatFileSize(freeBytes.Value)} free" : "";
            StorageStatusText.Text = $"Path valid{space}";
            StorageStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        }

        if (FileNamePreviewText is not null && FilePrefixBox is not null)
        {
            string prefix = AppSettings.SanitizeFileNamePrefix(FilePrefixBox.Text);
            FileNamePreviewText.Text = $"{prefix}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.{_settings.DefaultImageExtension}";
        }
    }

    private void OnStorageFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingUi) return;
        UpdateStorageValidation();
    }

    private void OnResetFolderClick(object sender, RoutedEventArgs e)
    {
        SaveFolderBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ShotSense");
        UpdateStorageValidation();
    }

    // ---- ACCESSIBILITY SUMMARY ----
    private void UpdateAccessibilitySummary()
    {
        if (A11yStatusText is null) return;
        string hc = SystemParameters.HighContrast ? "Active (solid SystemColors override)" : "Off";
        string osAnim = SystemParameters.ClientAreaAnimation ? "Enabled" : "Disabled";
        string effective = MotionPolicy.ShouldReduceMotion ? "Reduced motion active" : "Full spring motion active";
        A11yStatusText.Text = $"Windows High Contrast: {hc} · OS animations: {osAnim} · ShotSense motion: {effective}.";
    }

    // ---- SETTINGS LOAD / SAVE ----
    private void LoadSettingsUi()
    {
        _loadingUi = true;
        try
        {
            SaveFolderBox.Text = _settings.SaveFolder;
            FilePrefixBox.Text = _settings.FileNamePrefix;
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
            UpdateVersionText.Text = $"ShotSense v{typeof(MainHubWindow).Assembly.GetName().Version?.ToString(3) ?? "1.2.0"}";

            OcrLangBox.Items.Clear();
            OcrLangBox.Items.Add(new ComboBoxItem { Content = "Auto", Tag = "" });
            foreach (var lang in OcrService.GetAvailableLanguages())
                OcrLangBox.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Tag });
            var langMatch = OcrLangBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, _settings.PreferredOcrLanguage, StringComparison.OrdinalIgnoreCase));
            OcrLangBox.SelectedItem = langMatch ?? OcrLangBox.Items[0];

            foreach (var (key, box) in _hotkeyBoxes)
                box.Text = _settings.GetHotkey(key);
            UpdateShortcutConflictUi();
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
            ? "Custom per-feature settings active. Native 1:1 preserves exact monitor pixels; H.264 MP4, 8-bit GIF89a, and JPEG remain lossy."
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

    private void OnSetAllQualityMaxClick(object sender, RoutedEventArgs e) => OnGlobalQualityPillClick(BtnQualityMax, e);

    private static void SelectComboText(ComboBox box, string value)
    {
        var match = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase));
        box.SelectedItem = match ?? box.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    // ---- PALETTE & CUSTOM COLOURS ----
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
                FontSize = 12,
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
            var row = new Grid { Margin = new Thickness(0, 0, 14, 9) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });

            var colorLbl = new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            colorLbl.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
            row.Children.Add(colorLbl);

            var swatch = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(8),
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
                FontSize = 12,
                Padding = new Thickness(7, 4, 7, 4),
                TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = role,
                ToolTip = $"Enter hex colour for {label}"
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
            bool warn = textContrast < 4.5 || accContrast < 4.5;
            PaletteContrastHint.Text = $"Readability check · Text/Window {textContrast:F2}:1 · Button text/Accent {accContrast:F2}:1" +
                                       (warn ? " — WARNING: below WCAG AA (4.5:1)" : " · WCAG AA clear");
            PaletteContrastHint.SetResourceReference(TextBlock.ForegroundProperty, warn ? "Brush.Warning" : "Brush.TextMuted");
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
        if ((txt.Length != 6 && txt.Length != 7) || !ColorPalettePresets.TryParseRgb(txt, out byte r, out byte g, out byte b))
            return;
        ApplyTypedRoleColor(role, $"#{r:X2}{g:X2}{b:X2}");
    }

    private void OnCustomColorHexCommit(object sender, RoutedEventArgs e)
    {
        if (_loadingUi || sender is not TextBox box || box.Tag is not string role) return;
        string txt = box.Text.Trim();
        if (ColorPalettePresets.TryParseRgb(txt, out byte r, out byte g, out byte b))
            ApplyTypedRoleColor(role, $"#{r:X2}{g:X2}{b:X2}");
        else
            RefreshCustomColorEditorValues();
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
        PersistPaletteSettings("Custom palette ready");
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
            btn.BorderThickness = new Thickness(active ? 1.5 : 1);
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
            btn.BorderThickness = new Thickness(active ? 1.5 : 1);
        }
    }

    private void OnThemeModePillClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string mode) return;
        _pendingThemeMode = mode;
        HighlightThemeModeButtons();
        ApplyThemeSelection(mode);
    }

    private void OnApplyThemeClick(object sender, RoutedEventArgs e) => ApplyThemeSelection(_pendingThemeMode);

    private void ApplyThemeSelection(string mode)
    {
        _settings.ThemeMode = mode;
        bool wantDark = string.Equals(mode, "Dark", StringComparison.OrdinalIgnoreCase)
            ? true
            : string.Equals(mode, "Light", StringComparison.OrdinalIgnoreCase)
                ? false
                : ThemeService.SystemPrefersDark;

        string note = $"Applied {mode} theme";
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

    // ---- 5-DESTINATION NAVIGATION ----
    private void SwitchDestination(string destination)
    {
        _activeNav = destination;
        HomeView.Visibility = destination == "Home" ? Visibility.Visible : Visibility.Collapsed;
        StudioView.Visibility = destination == "Studio" ? Visibility.Visible : Visibility.Collapsed;
        LibraryView.Visibility = destination == "Library" ? Visibility.Visible : Visibility.Collapsed;
        ToolsView.Visibility = destination == "Tools" ? Visibility.Visible : Visibility.Collapsed;
        SettingsOuterView.Visibility = destination == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        int idx = Array.IndexOf(NavOrder, destination);
        if (idx < 0) idx = 0;
        double targetX = idx * 74.0;
        double fromX = TabIndicator.Margin.Left;
        if (MotionPolicy.ShouldReduceMotion || Math.Abs(fromX - targetX) < 0.5)
            TabIndicator.Margin = new Thickness(targetX, 0, 0, 0);
        else
            SpringAnimator.Shared.Animate(fromX, targetX, x => TabIndicator.Margin = new Thickness(x, 0, 0, 0), SpringConfig.Snappy);

        RefreshTabTextColors();

        if (destination == "Library")
            _ = RefreshLibraryFromDiskAsync();
        else if (destination == "Tools")
            UpdateContrastInspector();
        else if (destination == "Settings")
        {
            HighlightThemeModeButtons();
            HighlightActivePaletteChip();
            RefreshCustomColorEditorValues();
            UpdateStorageValidation();
            UpdateShortcutConflictUi();
            UpdateAccessibilitySummary();
        }
    }

    private void RefreshTabTextColors()
    {
        var onAccent = (System.Windows.Media.Brush)FindResource("Brush.TextOnAccent");
        var primary = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");
        var map = new (Button Btn, string Tag)[]
        {
            (TabHomeBtn, "Home"),
            (TabStudioBtn, "Studio"),
            (TabLibraryBtn, "Library"),
            (TabToolsBtn, "Tools"),
            (TabSettingsBtn, "Settings")
        };

        foreach (var (btn, tag) in map)
        {
            bool active = string.Equals(_activeNav, tag, StringComparison.OrdinalIgnoreCase);
            if (btn.Content is TextBlock tb)
            {
                tb.Foreground = active ? onAccent : primary;
                tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
            }
        }
    }

    private void OnNavTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string dest)
            SwitchDestination(dest);
    }

    private void OnSettingsNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string sectionName) return;
        if (FindName(sectionName) is FrameworkElement target)
            target.BringIntoView();
    }

    private void OnGoLibraryClick(object sender, RoutedEventArgs e) => SwitchDestination("Library");
    private void OnGoToolsClick(object sender, RoutedEventArgs e) => SwitchDestination("Tools");

    // ---- LAUNCHER ACTIONS ----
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
    private void OnRestoreLastCaptureClick(object sender, RoutedEventArgs e) => _restoreLastCapture();
    private void OnSummonQuickMenuClick(object sender, RoutedEventArgs e) => _onSummonQuickMenu();

    private void OnPinFromFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose an Image to Pin Above Windows",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico"
        };
        if (dlg.ShowDialog(this) == true)
            _pinRecent(dlg.FileName);
    }

    private void OnOcrFromFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose an Image for Offline OCR",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp"
        };
        if (dlg.ShowDialog(this) == true)
            _ = RunOcrOnFileAsync(dlg.FileName);
    }

    private async Task RunOcrOnFileAsync(string path)
    {
        try
        {
            var bmp = FrameBitmapBridge.LoadImagePreservingFidelity(path);
            if (bmp is null)
            {
                ShotSenseDialog.Show(this, "Could not open image", $"Unable to decode {Path.GetFileName(path)}.", ShotSenseDialogTone.Warning);
                return;
            }
            var frame = FrameBitmapBridge.FromBitmapSource(bmp);
            var res = await OcrService.RecognizeAsync(frame, _settings.PreferredOcrLanguage, _settings.ActiveOcrProfile.Mode);
            var win = new OcrResultWindow(frame, res, _settings, f =>
            {
                var ed = new AnnotationEditorWindow(f, null, _settings, ext => _settings.NextOutputPath("Shot", ext), (b, t) => _pinRecent(path), null, _onOpenFilePath);
                ed.Show();
            });
            win.Show();
        }
        catch (Exception ex)
        {
            AppLogger.Error("OCR", "Failed running OCR on image file", ex);
            ShotSenseDialog.Show(this, "OCR failed", ex.Message, ShotSenseDialogTone.Warning);
        }
    }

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
        UpdateShortcutConflictUi();
        _onSettingsSaved();
        SettingsSavedLabel.Text = $"Quick Menu shortcut set to {chord}";
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.O)
        {
            e.Handled = true;
            _onOpenFile();
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            string? target = key switch
            {
                Key.D1 => "Home",
                Key.D2 => "Studio",
                Key.D3 => "Library",
                Key.D4 => "Tools",
                Key.D5 => "Settings",
                _ => null
            };
            if (target is not null)
            {
                SwitchDestination(target);
                e.Handled = true;
            }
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

    private void OnWindowDragLeave(object sender, System.Windows.DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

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

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppLogger.DefaultLogDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", AppLogger.DefaultLogDirectory) { UseShellExecute = true });
    }

    private void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = _settings.SaveFolder,
            Description = "Choose where ShotSense saves screenshots, GIFs, and recordings"
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            SaveFolderBox.Text = dlg.SelectedPath;
            UpdateStorageValidation();
        }
    }

    private void OnResetHotkeysClick(object sender, RoutedEventArgs e)
    {
        _settings.Hotkeys = AppSettings.CreateDefaultHotkeys();
        foreach (var (key, box) in _hotkeyBoxes)
            box.Text = _settings.GetHotkey(key);
        UpdateShortcutConflictUi();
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
        if (!DisplayTopology.ValidateSaveFolder(SaveFolderBox.Text, out string? folderErr, out _))
        {
            ShotSenseDialog.Show(this, "Invalid save folder", folderErr ?? "Please pick a valid directory.", ShotSenseDialogTone.Warning);
            return;
        }
        _settings.SaveFolder = SaveFolderBox.Text.Trim();
        _settings.FileNamePrefix = AppSettings.SanitizeFileNamePrefix(FilePrefixBox.Text);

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
        UpdateShortcutConflictUi();
        UpdateStorageValidation();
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
                UpdateStatusText.Text = $"Check failed: {res.ErrorMessage}";
            else if (res.UpdateAvailable && res.LatestRelease is not null)
                NotifyUpdateAvailable(res);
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
            AppLogger.Error("Updater", "Update download/install failed", ex);
            UpdateStatusText.Text = $"Update failed: {ex.Message}";
            BtnBannerUpdate.IsEnabled = true;
            BtnInstallUpdate.IsEnabled = true;
            UpdateBannerProgress.Visibility = Visibility.Collapsed;
            UpdateSettingsProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) OnMaximizeClick(sender, e);
        else DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_settings.MinimizeToTrayOnClose) Hide();
        else System.Windows.Application.Current.Shutdown();
    }
}
