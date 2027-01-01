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
    string Kind,
    DateTime Timestamp,
    BitmapSource? Thumbnail,
    long SizeBytes = 0,
    bool Exists = true,
    bool IsExternal = false);

public partial class MainHubWindow : Window
{
    private static readonly string[] NavOrder = ["Home", "Studio", "Library", "Tools", "Settings"];

    private static readonly string[] SettingsPages =
    [
        "PageAppearance", "PageCapture", "PageQuality", "PageRecording",
        "PageShortcuts", "PageStorage", "PageAccessibility", "PageUpdates"
    ];

    private static readonly (string Group, string Key, string Label)[] HotkeyRows =
    [
        ("Capture", "Region", "Capture an area"),
        ("Capture", "Window", "Capture a window"),
        ("Capture", "Fullscreen", "Capture full screen"),
        ("Capture", "Scroll", "Scrolling capture"),
        ("Recording", "RecordMp4", "Record video (MP4)"),
        ("Recording", "RecordGif", "Record animated GIF"),
        ("Tools", "Ocr", "Extract text (OCR)"),
        ("Tools", "ColorPicker", "Colour picker"),
        ("Tools", "Ruler", "Ruler & caliper"),
        ("Overlay & Pins", "QuickMenu", "Open Quick Menu"),
        ("Overlay & Pins", "TogglePinClickThrough", "Unlock pinned images")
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
    private readonly Action<string, string>? _onFileRenamed;

    private readonly Dictionary<string, TextBox> _hotkeyBoxes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Border Swatch, TextBox HexBox)> _colorEditors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int W, int H)?> _dimCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LibraryItemInfo> _libraryItems = [];
    private readonly HashSet<string> _selectedPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _blockedHotkeyActions = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _deleteUndoTimer;
    private readonly DispatcherTimer _transparencySaveTimer;
    private DateTime _deleteUndoDeadlineUtc;
    private const double UndoDurationMs = 5000.0;
    private string _pendingThemeMode = "System";
    private string _activeNav = "Home";
    private string _activeSettingsPage = "PageAppearance";
    private string _libraryCategory = "All";
    private string? _suggestedFgHex;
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
        Action onSettingsSaved,
        Action<string, string>? onFileRenamed = null)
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
        _onFileRenamed = onFileRenamed;

        _deleteUndoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _deleteUndoTimer.Tick += OnDeleteUndoCountdownTick;
        _transparencySaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _transparencySaveTimer.Tick += (_, _) =>
        {
            _transparencySaveTimer.Stop();
            _settings.Save();
        };

        BuildHotkeyInputs(string.Empty);
        BuildPaletteSwatchesStrip();
        BuildCustomColorEditors();
        LoadSettingsUi();
        UpdatePrimaryCaptureUi();
        UpdateHeaderSubtitle();
        RefreshRecoveryBanner();
        UpdateContrastInspector();
        UpdateStorageValidation();
        UpdateAccessibilitySummary();
        SwitchSettingsPage("PageAppearance");
        SwitchDestination("Home");

        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.Mica, _settings, excludeFromCapture: true);
            UpdateHomeResponsiveLayout(ActualWidth);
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
            HighlightLibraryViewButtons();
            HighlightSettingsSidebar();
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

    public void NavigateTo(string destination) => Dispatcher.BeginInvoke(() => SwitchDestination(destination));

    public void NavigateToSettingsPage(string pageName)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SwitchDestination("Settings");
            SwitchSettingsPage(pageName);
        });
    }

    public void RefreshRecoveryBanner()
    {
        Dispatcher.BeginInvoke(() =>
        {
            bool hasRec = CaptureRecoveryStore.HasRecoverableCapture;
            BtnRestoreLastHome.Visibility = hasRec ? Visibility.Visible : Visibility.Collapsed;
            BtnStudioResume.Visibility = hasRec ? Visibility.Visible : Visibility.Collapsed;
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

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateHomeResponsiveLayout(e.NewSize.Width);

    private void UpdateHomeResponsiveLayout(double width)
    {
        if (HomeContentGrid is null || HomeLeftPanel is null || HomeRightPanel is null) return;
        bool narrow = width < 920;
        if (narrow)
        {
            HomeLeftCol.Width = new GridLength(1, GridUnitType.Star);
            HomeGapCol.Width = new GridLength(0);
            HomeRightCol.Width = new GridLength(0);
            Grid.SetColumn(HomeRightPanel, 0);
            Grid.SetRow(HomeRightPanel, 1);
            HomeRightPanel.Margin = new Thickness(0, 20, 0, 0);
        }
        else
        {
            HomeLeftCol.Width = new GridLength(1.15, GridUnitType.Star);
            HomeGapCol.Width = new GridLength(26);
            HomeRightCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(HomeRightPanel, 2);
            Grid.SetRow(HomeRightPanel, 0);
            HomeRightPanel.Margin = new Thickness(0);
        }
    }

    private void UpdatePrimaryCaptureUi()
    {
        string mode = _settings.LastCaptureMode;
        if (BtnPrimaryCapture is null) return;

        switch (mode)
        {
            case "Window":
                PrimaryCaptureLabel.Text = "Capture a window";
                PrimaryCaptureGlyph.Text = (string)FindResource("Glyph.Window");
                KeyPrimaryCapture.Text = _settings.GetHotkey("Window");
                break;
            case "Fullscreen":
                PrimaryCaptureLabel.Text = "Capture full screen";
                PrimaryCaptureGlyph.Text = (string)FindResource("Glyph.Fullscreen");
                KeyPrimaryCapture.Text = _settings.GetHotkey("Fullscreen");
                break;
            case "ScrollRegion":
                PrimaryCaptureLabel.Text = "Capture scrolling";
                PrimaryCaptureGlyph.Text = (string)FindResource("Glyph.Scroll");
                KeyPrimaryCapture.Text = _settings.GetHotkey("Scroll");
                break;
            default:
                PrimaryCaptureLabel.Text = "Capture an area";
                PrimaryCaptureGlyph.Text = (string)FindResource("Glyph.Region");
                KeyPrimaryCapture.Text = _settings.GetHotkey("Region");
                break;
        }

        RowRegion.Visibility = mode == "Region" ? Visibility.Collapsed : Visibility.Visible;
        RowWindow.Visibility = mode == "Window" ? Visibility.Collapsed : Visibility.Visible;
        RowFullscreen.Visibility = mode == "Fullscreen" ? Visibility.Collapsed : Visibility.Visible;
        RowScroll.Visibility = mode == "ScrollRegion" ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RememberAndRunCapture(string modeKey, Action run)
    {
        _settings.LastCaptureMode = modeKey;
        _settings.Save();
        UpdatePrimaryCaptureUi();
        run();
    }

    private void OnPrimaryCaptureClick(object sender, RoutedEventArgs e)
    {
        switch (_settings.LastCaptureMode)
        {
            case "Window": _triggerCapture(CaptureMode.Window); break;
            case "Fullscreen": _triggerFullscreen(); break;
            case "ScrollRegion": _triggerCapture(CaptureMode.ScrollRegion); break;
            default: _triggerCapture(CaptureMode.Region); break;
        }
    }

    private void UpdateHeaderSubtitle()
    {
        string ver = typeof(MainHubWindow).Assembly.GetName().Version?.ToString(3) ?? "1.4.0";
        FooterVersionText.Text = $"v{ver}";
        GlassStatusHint.Text = $"Current material: {GlassCapabilityService.GetStatusSummary(_settings)}";

        KeyRegion.Text = _settings.GetHotkey("Region");
        KeyWindow.Text = _settings.GetHotkey("Window");
        KeyFullscreen.Text = _settings.GetHotkey("Fullscreen");
        KeyScroll.Text = _settings.GetHotkey("Scroll");
        if (QuickMenuChordBadge is not null)
            QuickMenuChordBadge.Text = $"Active shortcut: {_settings.GetHotkey("QuickMenu")}";
        UpdatePrimaryCaptureUi();
    }

    public void RefreshRecentStrip(IReadOnlyList<RecentCaptureEntry> entries)
    {
        Dispatcher.BeginInvoke(() =>
        {
            RecentGridPanel.Children.Clear();
            EmptyHistoryPanel.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            RecentGridPanel.Visibility = entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            foreach (var entry in entries.Take(4))
                RecentGridPanel.Children.Add(BuildCompactThumbCard(entry, marginRight: 10, marginBottom: 10));

            StudioRecentWrap.Children.Clear();
            var editable = entries.Where(e => MediaLibraryHelper.IsImageKind(e.Kind) || MediaLibraryHelper.IsGifKind(e.Kind)).Take(8).ToList();
            StudioEmptyText.Visibility = editable.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var entry in editable)
            {
                var card = BuildCompactThumbCard(entry, marginRight: 10, marginBottom: 10);
                card.Width = 196;
                StudioRecentWrap.Children.Add(card);
            }

            if (IsLoaded)
                _ = RefreshLibraryFromDiskAsync();
        });
    }

    private Border BuildCompactThumbCard(RecentCaptureEntry entry, double marginRight, double marginBottom)
    {
        var card = new Border
        {
            Margin = new Thickness(0, 0, marginRight, marginBottom),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(6),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceSubtle");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.BorderSubtle");

        var stack = new StackPanel();
        var previewHost = new Border
        {
            Height = 86,
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true
        };
        previewHost.SetResourceReference(Border.BackgroundProperty, "Brush.Canvas");

        if (entry.Thumbnail is not null)
        {
            previewHost.Child = new System.Windows.Controls.Image { Source = entry.Thumbnail, Stretch = Stretch.UniformToFill };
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
            badge.SetResourceReference(TextBlock.ForegroundProperty, MediaLibraryHelper.IsVideoKind(entry.Kind) || MediaLibraryHelper.IsGifKind(entry.Kind) ? "Brush.Recording" : "Brush.TextSecondary");
            previewHost.Child = badge;
        }
        previewHost.MouseLeftButtonDown += (_, _) => _openRecent(entry.FilePath);
        stack.Children.Add(previewHost);

        stack.Children.Add(new TextBlock
        {
            Text = Path.GetFileName(entry.FilePath),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = entry.FilePath,
            Margin = new Thickness(2, 6, 2, 1)
        });

        var dims = GetCachedDimensions(entry.FilePath, entry.Kind);
        string meta = dims is { } d ? $"{entry.Kind} · {d.W}×{d.H}" : $"{entry.Kind} · {entry.Timestamp:MMM d, HH:mm}";
        var metaText = new TextBlock
        {
            Text = meta,
            FontSize = 11,
            Margin = new Thickness(2, 0, 2, 4)
        };
        metaText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        stack.Children.Add(metaText);

        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        if (MediaLibraryHelper.IsImageKind(entry.Kind))
        {
            row.Children.Add(MakeQuietBtn("Copy", () => _copyRecent(entry.FilePath)));
            row.Children.Add(MakeQuietBtn("Edit", () => _openRecent(entry.FilePath)));
        }
        else
        {
            row.Children.Add(MakeQuietBtn("Open", () => _openRecent(entry.FilePath)));
        }
        row.Children.Add(MakeQuietBtn("Reveal", () => RevealInExplorer(entry.FilePath)));
        row.Children.Add(MakeQuietBtn("Delete", () => _deleteRecent(entry.FilePath)));
        stack.Children.Add(row);

        card.Child = stack;
        return card;
    }

    private (int W, int H)? GetCachedDimensions(string path, string kind)
    {
        if (!MediaLibraryHelper.IsImageKind(kind) && !MediaLibraryHelper.IsGifKind(kind)) return null;
        if (_dimCache.TryGetValue(path, out var d)) return d;
        d = File.Exists(path) ? MediaLibraryHelper.ReadImageDimensions(path) : null;
        _dimCache[path] = d;
        return d;
    }

    private Button MakeQuietBtn(string text, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 11,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 2, 0),
            Style = (Style)FindResource("TertiaryButton")
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    // ---- LIBRARY (Grid + List, Dimensions, Multi-Select, Rename, Distinct Empty States) ----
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
                            f.FullName, f.Name, MediaLibraryHelper.NormalizeKind(f.FullName),
                            f.LastWriteTimeUtc, f.Length, true, false);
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
                    try { var fi = new FileInfo(extPath); size = fi.Length; mtime = fi.LastWriteTimeUtc; }
                    catch { }
                }
                map[extPath] = new LibraryItemInfo(
                    extPath, Path.GetFileName(extPath), MediaLibraryHelper.NormalizeKind(extPath),
                    mtime, size, exists, true);
            }
            return map.Values.ToList();
        });

        _libraryItems.Clear();
        _libraryItems.AddRange(scanned);
        _selectedPaths.IntersectWith(_libraryItems.Select(i => i.FilePath));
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

        bool isGrid = !string.Equals(_settings.LibraryViewMode, "List", StringComparison.OrdinalIgnoreCase);
        LibraryGridHost.Visibility = isGrid ? Visibility.Visible : Visibility.Collapsed;
        LibraryListBox.Visibility = isGrid ? Visibility.Collapsed : Visibility.Visible;

        LibraryGridWrap.Children.Clear();
        LibraryListBox.Items.Clear();

        if (isGrid)
        {
            foreach (var item in filtered)
                LibraryGridWrap.Children.Add(BuildLibraryGridCard(item));
        }
        else
        {
            foreach (var item in filtered)
                LibraryListBox.Items.Add(BuildLibraryListRow(item));
        }

        // Distinct empty state vs filtered search no-match state
        if (filtered.Count == 0)
        {
            LibraryEmptyState.Visibility = Visibility.Visible;
            bool isFiltering = !string.IsNullOrWhiteSpace(query) || !string.Equals(_libraryCategory, "All", StringComparison.OrdinalIgnoreCase);
            if (_libraryItems.Count == 0)
            {
                LibraryEmptyGlyph.Text = (string)FindResource("Glyph.Library");
                LibraryEmptyTitle.Text = "No captures yet";
                LibraryEmptyDesc.Text = "Screenshots, recordings, and opened images will collect here automatically.";
                BtnLibraryEmptyCta.Content = "Take a screenshot";
                BtnLibraryEmptyCta.Tag = "Capture";
            }
            else if (isFiltering)
            {
                LibraryEmptyGlyph.Text = (string)FindResource("Glyph.Search");
                LibraryEmptyTitle.Text = string.IsNullOrWhiteSpace(query) ? $"No {_libraryCategory.ToLowerInvariant()} found" : $"No results for \"{query.Trim()}\"";
                LibraryEmptyDesc.Text = "Try clearing your search or switching category filters.";
                BtnLibraryEmptyCta.Content = "Clear filters";
                BtnLibraryEmptyCta.Tag = "Clear";
            }
        }
        else
        {
            LibraryEmptyState.Visibility = Visibility.Collapsed;
        }

        HighlightLibraryCategoryChips();
        HighlightLibraryViewButtons();
        UpdateSelectionBar();
    }

    private Border BuildLibraryGridCard(LibraryItemInfo item)
    {
        bool selected = _selectedPaths.Contains(item.FilePath);
        var card = new Border
        {
            Width = 212,
            Margin = new Thickness(0, 0, 12, 12),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8),
            BorderThickness = new Thickness(selected ? 1.5 : 1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = item.FilePath
        };
        card.SetResourceReference(Border.BackgroundProperty, selected ? "Brush.SurfaceSelected" : "Brush.Surface");
        card.SetResourceReference(Border.BorderBrushProperty, selected ? "Brush.Accent" : "Brush.BorderSubtle");

        var stack = new StackPanel();
        var thumbHost = new Border
        {
            Height = 114,
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true
        };
        thumbHost.SetResourceReference(Border.BackgroundProperty, "Brush.Canvas");
        var kindTxt = new TextBlock
        {
            Text = item.Exists ? item.Kind : "Missing",
            FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        kindTxt.SetResourceReference(TextBlock.ForegroundProperty, !item.Exists ? "Brush.Warning" : (MediaLibraryHelper.IsVideoKind(item.Kind) || MediaLibraryHelper.IsGifKind(item.Kind) ? "Brush.Recording" : "Brush.TextSecondary"));
        thumbHost.Child = kindTxt;

        if (item.Exists && (MediaLibraryHelper.IsImageKind(item.Kind) || MediaLibraryHelper.IsGifKind(item.Kind)))
            LoadThumbAsync(item.FilePath, 320, thumbHost);

        stack.Children.Add(thumbHost);

        stack.Children.Add(new TextBlock
        {
            Text = item.FileName,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = item.FilePath,
            Margin = new Thickness(2, 7, 2, 1)
        });

        var dims = GetCachedDimensions(item.FilePath, item.Kind);
        string meta = dims is { } d
            ? $"{d.W}×{d.H} · {MediaLibraryHelper.FormatFileSize(item.SizeBytes)}"
            : $"{item.Kind} · {(item.Exists ? MediaLibraryHelper.FormatFileSize(item.SizeBytes) : "Missing")}";
        var metaBlock = new TextBlock { Text = meta, FontSize = 11, Margin = new Thickness(2, 0, 2, 0) };
        metaBlock.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        stack.Children.Add(metaBlock);

        card.Child = stack;
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                if (item.Exists) _openRecent(item.FilePath);
                return;
            }
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                if (!_selectedPaths.Add(item.FilePath)) _selectedPaths.Remove(item.FilePath);
            }
            else
            {
                _selectedPaths.Clear();
                _selectedPaths.Add(item.FilePath);
            }
            ApplyLibraryFilter();
        };
        return card;
    }

    private FrameworkElement BuildLibraryListRow(LibraryItemInfo item)
    {
        var grid = new Grid { Tag = item.FilePath };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var thumb = new Border { Width = 44, Height = 30, CornerRadius = new CornerRadius(6), ClipToBounds = true, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        thumb.SetResourceReference(Border.BackgroundProperty, "Brush.Canvas");
        var k = new TextBlock { Text = item.Kind, FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"), FontSize = 10, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        k.SetResourceReference(TextBlock.ForegroundProperty, item.Exists ? "Brush.TextSecondary" : "Brush.Warning");
        thumb.Child = k;
        if (item.Exists && (MediaLibraryHelper.IsImageKind(item.Kind) || MediaLibraryHelper.IsGifKind(item.Kind)))
            LoadThumbAsync(item.FilePath, 110, thumb);
        Grid.SetColumn(thumb, 0);
        grid.Children.Add(thumb);

        var name = new TextBlock
        {
            Text = item.FileName,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = item.FilePath
        };
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var dims = GetCachedDimensions(item.FilePath, item.Kind);
        var dimTxt = new TextBlock { Text = dims is { } d ? $"{d.W}×{d.H}" : item.Kind, FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        dimTxt.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");
        Grid.SetColumn(dimTxt, 2);
        grid.Children.Add(dimTxt);

        var sizeTxt = new TextBlock { Text = item.Exists ? MediaLibraryHelper.FormatFileSize(item.SizeBytes) : "Missing", FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        sizeTxt.SetResourceReference(TextBlock.ForegroundProperty, item.Exists ? "Brush.TextSecondary" : "Brush.Warning");
        Grid.SetColumn(sizeTxt, 3);
        grid.Children.Add(sizeTxt);

        var dateTxt = new TextBlock { Text = item.LastWriteUtc == DateTime.MinValue ? "—" : item.LastWriteUtc.ToLocalTime().ToString("MMM d, HH:mm"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        dateTxt.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        Grid.SetColumn(dateTxt, 4);
        grid.Children.Add(dateTxt);

        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (item.Exists)
        {
            actions.Children.Add(MakeQuietBtn("Open", () => _openRecent(item.FilePath)));
            if (MediaLibraryHelper.IsImageKind(item.Kind))
                actions.Children.Add(MakeQuietBtn("Copy", () => _copyRecent(item.FilePath)));
            actions.Children.Add(MakeQuietBtn("Reveal", () => RevealInExplorer(item.FilePath)));
        }
        actions.Children.Add(MakeQuietBtn("Delete", () => _deleteRecent(item.FilePath)));
        Grid.SetColumn(actions, 5);
        grid.Children.Add(actions);

        return grid;
    }

    private void LoadThumbAsync(string path, int decodeW, Border target)
    {
        target.Tag = path;
        _ = Task.Run(() =>
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.DecodePixelWidth = decodeW;
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(path);
                bi.EndInit();
                bi.Freeze();
                Dispatcher.BeginInvoke(() =>
                {
                    if (Equals(target.Tag, path))
                        target.Child = new System.Windows.Controls.Image { Source = bi, Stretch = Stretch.UniformToFill };
                }, DispatcherPriority.Background);
            }
            catch { /* unreadable or missing file thumbnail shows clean fallback icon */ }
        });
    }

    private void UpdateSelectionBar()
    {
        int count = _selectedPaths.Count;
        LibrarySelectionBar.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LibrarySelectedCountText.Text = count == 1 ? "1 item selected" : $"{count} items selected";
        bool single = count == 1;
        string? singlePath = single ? _selectedPaths.First() : null;
        var singleItem = singlePath is null ? null : _libraryItems.FirstOrDefault(i => string.Equals(i.FilePath, singlePath, StringComparison.OrdinalIgnoreCase));
        BtnSelOpen.IsEnabled = single && singleItem?.Exists == true;
        BtnSelCopy.IsEnabled = single && singleItem?.Exists == true && MediaLibraryHelper.IsImageKind(singleItem.Kind);
        BtnSelRename.IsEnabled = single && singleItem?.Exists == true;
        BtnSelReveal.IsEnabled = single && singleItem?.Exists == true;
    }

    private void OnLibraryListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedPaths.Clear();
        foreach (var obj in LibraryListBox.SelectedItems)
        {
            if (obj is FrameworkElement fe && fe.Tag is string path)
                _selectedPaths.Add(path);
        }
        UpdateSelectionBar();
    }

    private void OnLibSelOpenClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPaths.FirstOrDefault() is { } p && File.Exists(p)) _openRecent(p);
    }

    private void OnLibSelCopyClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPaths.FirstOrDefault() is { } p && File.Exists(p)) _copyRecent(p);
    }

    private void OnLibSelRevealClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPaths.FirstOrDefault() is { } p && File.Exists(p)) RevealInExplorer(p);
    }

    private void OnLibSelRenameClick(object sender, RoutedEventArgs e)
    {
        if (_selectedPaths.FirstOrDefault() is not { } oldPath || !File.Exists(oldPath)) return;
        string currentBase = Path.GetFileNameWithoutExtension(oldPath);
        string? newBase = ShotSenseDialog.Prompt(this, "Rename file", $"Enter a new name (extension {Path.GetExtension(oldPath)} is kept):", currentBase, "Rename");
        if (newBase is null) return;
        if (MediaLibraryHelper.TryRenameFile(oldPath, newBase, out string newPath, out string? err))
        {
            _selectedPaths.Remove(oldPath);
            _selectedPaths.Add(newPath);
            _dimCache.Remove(oldPath);
            _onFileRenamed?.Invoke(oldPath, newPath);
            _ = RefreshLibraryFromDiskAsync();
            SetStatus($"Renamed to {Path.GetFileName(newPath)}");
        }
        else
        {
            ShotSenseDialog.Show(this, "Could not rename file", err ?? "Rename failed.", ShotSenseDialogTone.Warning);
        }
    }

    private void OnLibSelDeleteClick(object sender, RoutedEventArgs e)
    {
        var targets = _selectedPaths.ToList();
        if (targets.Count == 0) return;

        if (targets.Count > 1)
        {
            var confirm = ShotSenseDialog.Show(
                this,
                $"Delete {targets.Count} files?",
                $"Only the last deleted item can be restored from the 5-second undo bar. Delete all {targets.Count} selected items?",
                ShotSenseDialogTone.Warning,
                primaryLabel: $"Delete {targets.Count}",
                secondaryLabel: null,
                cancelLabel: "Cancel");
            if (confirm != ShotSenseDialogResult.Primary) return;
        }

        _selectedPaths.Clear();
        foreach (var p in targets)
            _deleteRecent(p);
    }

    private void OnLibSelClearClick(object sender, RoutedEventArgs e)
    {
        _selectedPaths.Clear();
        LibraryListBox.SelectedItems.Clear();
        ApplyLibraryFilter();
    }

    private void OnLibraryViewGridClick(object sender, RoutedEventArgs e)
    {
        _settings.LibraryViewMode = "Grid";
        _settings.Save();
        ApplyLibraryFilter();
    }

    private void OnLibraryViewListClick(object sender, RoutedEventArgs e)
    {
        _settings.LibraryViewMode = "List";
        _settings.Save();
        ApplyLibraryFilter();
    }

    private void HighlightLibraryViewButtons()
    {
        if (BtnLibGrid is null || BtnLibList is null) return;
        bool isGrid = !string.Equals(_settings.LibraryViewMode, "List", StringComparison.OrdinalIgnoreCase);
        var hover = (System.Windows.Media.Brush)FindResource("Brush.SurfaceHover");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var sec = (System.Windows.Media.Brush)FindResource("Brush.TextSecondary");
        BtnLibGrid.Background = isGrid ? hover : System.Windows.Media.Brushes.Transparent;
        BtnLibGrid.Foreground = isGrid ? accent : sec;
        BtnLibList.Background = !isGrid ? hover : System.Windows.Media.Brushes.Transparent;
        BtnLibList.Foreground = !isGrid ? accent : sec;
    }

    private void OnLibraryEmptyCtaClick(object sender, RoutedEventArgs e)
    {
        if (Equals(BtnLibraryEmptyCta.Tag, "Clear"))
        {
            LibrarySearchBox.Text = string.Empty;
            _libraryCategory = "All";
            ApplyLibraryFilter();
        }
        else
        {
            _triggerCapture(CaptureMode.Region);
        }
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
        var sel = (System.Windows.Media.Brush)FindResource("Brush.SurfaceSelected");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var surface = (System.Windows.Media.Brush)FindResource("Brush.Surface");
        var border = (System.Windows.Media.Brush)FindResource("Brush.Border");
        var textPri = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        foreach (var btn in LibraryFilterPanel.Children.OfType<Button>())
        {
            bool active = string.Equals(btn.Tag as string, _libraryCategory, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? sel : surface;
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

    // ---- CONTRAST INSPECTOR (Unrounded WCAG 2.1 + Suggest Accessible Fix!) ----
    private void UpdateContrastInspector()
    {
        if (ContrastFgBox is null || ContrastBgBox is null || ContrastFgSwatch is null || ContrastBgSwatch is null ||
            ContrastPreviewCard is null || ContrastSampleLarge is null || ContrastSampleBody is null ||
            ContrastRatioBig is null || ContrastErrorHint is null || ContrastSuggestBanner is null ||
            BadgeAaNormal is null || BadgeAaaNormal is null || BadgeAaLarge is null || BadgeAaaLarge is null)
            return;

        string fgRaw = ContrastFgBox.Text.Trim();
        string bgRaw = ContrastBgBox.Text.Trim();

        bool fgOk = ColorPalettePresets.TryParseRgb(fgRaw, out byte fr, out byte fg, out byte fb);
        bool bgOk = ColorPalettePresets.TryParseRgb(bgRaw, out byte br, out byte bg, out byte bb);

        if (!fgOk || !bgOk)
        {
            ContrastErrorHint.Text = !fgOk && !bgOk
                ? "Enter valid 3- or 6-digit hex colours."
                : (!fgOk ? "Text colour must be a valid hex colour (e.g. #F4F6F8)." : "Background must be a valid hex colour (e.g. #101215).");
            ContrastErrorHint.Visibility = Visibility.Visible;
            ContrastSuggestBanner.Visibility = Visibility.Collapsed;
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

        double ratio = new ColorInfo(fr, fg, fb).ContrastRatio(new ColorInfo(br, bg, bb));
        ContrastRatioBig.Text = $"{ratio:F2} : 1";

        SetContrastBadge(BadgeAaNormal, TextAaNormal, ratio >= 4.5);
        SetContrastBadge(BadgeAaaNormal, TextAaaNormal, ratio >= 7.0);
        SetContrastBadge(BadgeAaLarge, TextAaLarge, ratio >= 3.0);
        SetContrastBadge(BadgeAaaLarge, TextAaaLarge, ratio >= 4.5);

        if (ratio < 4.5)
        {
            _suggestedFgHex = ColorPalettePresets.SuggestAccessibleForeground(fgHex, bgHex, 4.5);
            if (_suggestedFgHex is not null)
            {
                double newRatio = ColorPalettePresets.ContrastRatio(_suggestedFgHex, bgHex);
                ContrastSuggestText.Text = $"Below AA (4.5:1). Suggested text colour: {_suggestedFgHex} ({newRatio:F2}:1).";
                ContrastSuggestBanner.Visibility = Visibility.Visible;
            }
        }
        else
        {
            _suggestedFgHex = null;
            ContrastSuggestBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void OnApplyContrastSuggestionClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_suggestedFgHex))
            ContrastFgBox.Text = _suggestedFgHex;
    }

    private void SetContrastBadge(Border badge, TextBlock label, bool pass)
    {
        badge.SetResourceReference(Border.BackgroundProperty, pass ? "Brush.SuccessTint" : "Brush.DangerTint");
        badge.SetResourceReference(Border.BorderBrushProperty, pass ? "Brush.Success" : "Brush.Danger");
        badge.BorderThickness = new Thickness(1);
        label.Text = pass ? "✓ PASS" : "✕ FAIL";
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
            string hex = $"#{r:X2}{g:X2}{b:X2}";
            SetStatus(FrameBitmapBridge.TryCopyText(hex) ? $"Copied {hex}" : "Clipboard busy — try again");
        }
    }

    private void OnCopyContrastBgClick(object sender, RoutedEventArgs e)
    {
        if (ColorPalettePresets.TryParseRgb(ContrastBgBox.Text, out byte r, out byte g, out byte b))
        {
            string hex = $"#{r:X2}{g:X2}{b:X2}";
            SetStatus(FrameBitmapBridge.TryCopyText(hex) ? $"Copied {hex}" : "Clipboard busy — try again");
        }
    }

    // ---- SEARCHABLE GROUPED SHORTCUTS WITH PER-ROW RESET ----
    private void BuildHotkeyInputs(string filter)
    {
        HotkeysGroupedPanel.Children.Clear();
        _hotkeyBoxes.Clear();
        var defaults = AppSettings.CreateDefaultHotkeys();
        string q = filter.Trim();

        var groups = HotkeyRows
            .Where(r => q.Length == 0 || r.Label.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Group.Contains(q, StringComparison.OrdinalIgnoreCase) || _settings.GetHotkey(r.Key).Contains(q, StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => r.Group);

        foreach (var grp in groups)
        {
            var hdr = new TextBlock
            {
                Text = grp.Key.ToUpperInvariant(),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(6, 10, 0, 6)
            };
            hdr.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
            HotkeysGroupedPanel.Children.Add(hdr);

            foreach (var (_, key, label) in grp)
            {
                var row = new Grid { Margin = new Thickness(6, 0, 4, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
                row.Children.Add(lbl);

                var box = new TextBox
                {
                    Style = (Style)FindResource("StudioTextBox"),
                    IsReadOnly = true,
                    Text = _settings.GetHotkey(key),
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                    FontSize = 12,
                    Padding = new Thickness(8, 5, 8, 5),
                    TextAlignment = TextAlignment.Center,
                    Tag = key,
                    ToolTip = "Click and press a key combination (Backspace clears)"
                };
                box.PreviewKeyDown += OnHotkeyBoxKeyDown;
                Grid.SetColumn(box, 1);
                row.Children.Add(box);

                var resetBtn = new Button
                {
                    Style = (Style)FindResource("TertiaryButton"),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(6, 0, 0, 0),
                    Content = "Reset",
                    FontSize = 11.5,
                    ToolTip = defaults.TryGetValue(key, out var def) ? $"Reset to {def}" : "Reset shortcut"
                };
                resetBtn.Click += (_, _) =>
                {
                    if (defaults.TryGetValue(key, out var d))
                    {
                        _settings.Hotkeys[key] = d;
                        box.Text = d;
                        UpdateShortcutConflictUi();
                    }
                };
                Grid.SetColumn(resetBtn, 2);
                row.Children.Add(resetBtn);

                _hotkeyBoxes[key] = box;
                HotkeysGroupedPanel.Children.Add(row);
            }
        }
        UpdateShortcutConflictUi();
    }

    private void OnShortcutSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (ShortcutSearchPlaceholder is not null)
            ShortcutSearchPlaceholder.Visibility = string.IsNullOrEmpty(ShortcutSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        BuildHotkeyInputs(ShortcutSearchBox.Text);
    }

    private void UpdateShortcutConflictUi()
    {
        var current = new Dictionary<string, string>(_settings.Hotkeys, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, box) in _hotkeyBoxes)
            current[k] = box.Text.Trim();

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
            msgs.Add($"Used by Windows or another app: {string.Join(", ", _blockedHotkeyActions)}.");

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
        if (sender is not TextBox box || box.Tag is not string actionKey) return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            return;

        if (key == Key.Back || key == Key.Delete)
        {
            box.Text = string.Empty;
            _settings.Hotkeys[actionKey] = string.Empty;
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
        string chord = string.Join("+", parts);
        box.Text = chord;
        _settings.Hotkeys[actionKey] = chord;
        UpdateShortcutConflictUi();
    }

    // ---- STORAGE & ACCESSIBILITY ----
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
            string space = freeBytes.HasValue ? $" · {MediaLibraryHelper.FormatFileSize(freeBytes.Value)} available" : "";
            StorageStatusText.Text = $"Ready{space}";
            StorageStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextMuted");
        }
        FileNamePreviewText.Text = $"Example: {AppSettings.SanitizeFileNamePrefix(FilePrefixBox.Text)}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.{_settings.DefaultImageExtension}";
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

    private void UpdateAccessibilitySummary()
    {
        if (A11yStatusText is null) return;
        string hc = SystemParameters.HighContrast ? "On (system high-contrast colours active)" : "Off";
        string osAnim = SystemParameters.ClientAreaAnimation ? "Enabled" : "Disabled";
        string eff = MotionPolicy.ShouldReduceMotion ? "Reduced motion active" : "Standard animations active";
        A11yStatusText.Text = $"Windows High Contrast: {hc}\nWindows animations: {osAnim}\nShotSense motion: {eff}";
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
            PalettePresetBox.Items.Add(new ComboBoxItem { Content = "Custom colours", Tag = ColorPalettePresets.CustomPresetId });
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
            UpdateVersionText.Text = $"ShotSense v{typeof(MainHubWindow).Assembly.GetName().Version?.ToString(3) ?? "1.4.0"}";

            OcrLangBox.Items.Clear();
            OcrLangBox.Items.Add(new ComboBoxItem { Content = "Auto", Tag = "" });
            foreach (var lang in OcrService.GetAvailableLanguages())
                OcrLangBox.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Tag });
            var langMatch = OcrLangBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag as string, _settings.PreferredOcrLanguage, StringComparison.OrdinalIgnoreCase));
            OcrLangBox.SelectedItem = langMatch ?? OcrLangBox.Items[0];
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
        var sel = (System.Windows.Media.Brush)FindResource("Brush.SurfaceSelected");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var surface = (System.Windows.Media.Brush)FindResource("Brush.Surface");
        var border = (System.Windows.Media.Brush)FindResource("Brush.Border");
        var textPri = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");

        foreach (var btn in new[] { BtnQualityMax, BtnQualityBalanced, BtnQualityCompact })
        {
            bool isOn = string.Equals(btn.Tag as string, active, StringComparison.OrdinalIgnoreCase);
            btn.Background = isOn ? sel : surface;
            btn.BorderBrush = isOn ? accent : border;
            btn.BorderThickness = new Thickness(isOn ? 1.5 : 1);
            if (btn.Content is TextBlock tb)
                tb.Foreground = isOn ? accent : textPri;
        }
        var g = QualityProfiles.GetGlobal(active);
        GlobalQualityDesc.Text = string.Equals(active, QualityProfiles.CustomGlobalId, StringComparison.OrdinalIgnoreCase)
            ? "Custom quality options selected. MP4 H.264, 8-bit GIF, and JPEG are lossy formats."
            : g.Description;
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
    }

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
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(9, 6, 11, 6),
                Style = (Style)FindResource("GhostButton"),
                Tag = preset.Id,
                ToolTip = preset.DisplayName
            };
            var sp = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(FrameBitmapBridge.ParseHexColor(preset.Dark.Accent, Colors.Teal)),
                Margin = new Thickness(0, 0, 7, 0)
            });
            sp.Children.Add(new TextBlock { Text = preset.DisplayName.Replace(" (Default)", ""), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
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

    private void BuildCustomColorEditors()
    {
        CustomColorsGrid.Children.Clear();
        _colorEditors.Clear();
        var roles = ColorPalettePresets.EditableRoles.ToList();
        roles.Add(("Annotation", "Default drawing colour"));

        foreach (var (role, label) in roles)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 14, 9) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(98) });

            var lbl = new TextBlock { Text = label, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
            row.Children.Add(lbl);

            var swatch = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(7),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "Brush.BorderStrong");
            swatch.MouseLeftButtonDown += (_, _) => OpenColorRolePicker(role, label);
            Grid.SetColumn(swatch, 1);
            row.Children.Add(swatch);

            var hexBox = new TextBox
            {
                Style = (Style)FindResource("StudioTextBox"),
                FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Mono"),
                FontSize = 11.5,
                Padding = new Thickness(6, 4, 6, 4),
                TextAlignment = TextAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = role
            };
            hexBox.TextChanged += OnCustomColorHexChanged;
            hexBox.LostFocus += OnCustomColorHexCommit;
            hexBox.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { OnCustomColorHexCommit(hexBox, new RoutedEventArgs()); ke.Handled = true; } };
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
            PaletteContrastHint.Text = $"Readability · Text {textContrast:F2}:1 · Accent button {accContrast:F2}:1" + (warn ? " — low contrast warning" : " · AA clear");
            PaletteContrastHint.SetResourceReference(TextBlock.ForegroundProperty, warn ? "Brush.Warning" : "Brush.TextMuted");
        }
        finally { _loadingUi = prevLoading; }
    }

    private void PersistPaletteSettings(string statusText)
    {
        try
        {
            _settings.Save();
            PaletteSavedHint.Text = statusText;
            SettingsSavedLabel.Text = "Saved";
            SetStatus(statusText);
        }
        catch (Exception ex)
        {
            PaletteSavedHint.Text = $"Could not save: {ex.Message}";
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
            if (persist) PersistPaletteSettings($"Saved {label} ({hex})");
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
        if ((txt.Length != 6 && txt.Length != 7) || !ColorPalettePresets.TryParseRgb(txt, out byte r, out byte g, out byte b)) return;
        ApplyTypedRoleColor(role, $"#{r:X2}{g:X2}{b:X2}");
    }

    private void OnCustomColorHexCommit(object sender, RoutedEventArgs e)
    {
        if (_loadingUi || sender is not TextBox box || box.Tag is not string role) return;
        if (ColorPalettePresets.TryParseRgb(box.Text.Trim(), out byte r, out byte g, out byte b))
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
            PersistPaletteSettings($"Saved drawing colour ({hex})");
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
            PersistPaletteSettings(id == ColorPalettePresets.CustomPresetId ? "Custom palette active" : $"Applied {ColorPalettePresets.GetPreset(id).DisplayName.Replace(" (Default)", "")}");
        }
    }

    private void OnCopyPresetToCustomClick(object sender, RoutedEventArgs e)
    {
        _settings.CustomPalette = _settings.GetActiveColorPalette(ThemeService.IsDarkActive).Clone();
        _settings.ColorPalettePreset = ColorPalettePresets.CustomPresetId;
        _loadingUi = true;
        SelectComboTag(PalettePresetBox, ColorPalettePresets.CustomPresetId);
        _loadingUi = false;
        AdvancedPaletteExpander.IsExpanded = true;
        ThemeService.Apply(_settings);
        RefreshCustomColorEditorValues();
        PersistPaletteSettings("Ready to customize");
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
        PersistPaletteSettings("Reset to ShotSense Green");
    }

    private void HighlightThemeModeButtons()
    {
        if (BtnThemeSystem is null || BtnThemeLight is null || BtnThemeDark is null) return;
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var border = (System.Windows.Media.Brush)FindResource("Brush.Border");
        var sel = (System.Windows.Media.Brush)FindResource("Brush.SurfaceSelected");
        var surface = (System.Windows.Media.Brush)FindResource("Brush.Surface");
        foreach (var btn in new[] { BtnThemeSystem, BtnThemeLight, BtnThemeDark })
        {
            bool active = string.Equals(btn.Tag as string, _pendingThemeMode, StringComparison.OrdinalIgnoreCase);
            btn.BorderBrush = active ? accent : border;
            btn.BorderThickness = new Thickness(active ? 2 : 1);
            btn.Background = active ? sel : surface;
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
            }
        }
        ThemeService.Apply(_settings);
        HighlightThemeModeButtons();
        HighlightActivePaletteChip();
        RefreshCustomColorEditorValues();
        PersistPaletteSettings($"Applied {mode} theme");
    }

    // ---- NAVIGATION ----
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

        if (destination == "Library") _ = RefreshLibraryFromDiskAsync();
        else if (destination == "Tools") UpdateContrastInspector();
        else if (destination == "Settings")
        {
            HighlightSettingsSidebar();
            HighlightThemeModeButtons();
            HighlightActivePaletteChip();
            RefreshCustomColorEditorValues();
            UpdateStorageValidation();
            UpdateShortcutConflictUi();
            UpdateAccessibilitySummary();
        }
    }

    private void SwitchSettingsPage(string pageName)
    {
        _activeSettingsPage = pageName;
        foreach (var p in SettingsPages)
        {
            if (FindName(p) is FrameworkElement fe)
                fe.Visibility = string.Equals(p, pageName, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
        }
        SettingsSaveRow.Visibility = pageName is "PageAccessibility" ? Visibility.Collapsed : Visibility.Visible;
        SettingsTabView.ScrollToTop();
        HighlightSettingsSidebar();
    }

    private void HighlightSettingsSidebar()
    {
        if (SettingsSidebarPanel is null) return;
        var sel = (System.Windows.Media.Brush)FindResource("Brush.SurfaceSelected");
        var accent = (System.Windows.Media.Brush)FindResource("Brush.Accent");
        var sec = (System.Windows.Media.Brush)FindResource("Brush.TextSecondary");
        foreach (var btn in SettingsSidebarPanel.Children.OfType<Button>())
        {
            bool active = string.Equals(btn.Tag as string, _activeSettingsPage, StringComparison.Ordinal);
            btn.Background = active ? sel : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = active ? accent : sec;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
        }
    }

    private void RefreshTabTextColors()
    {
        var primary = (System.Windows.Media.Brush)FindResource("Brush.TextPrimary");
        var secondary = (System.Windows.Media.Brush)FindResource("Brush.TextSecondary");
        var map = new (Button Btn, string Tag)[]
        {
            (TabHomeBtn, "Home"), (TabStudioBtn, "Studio"), (TabLibraryBtn, "Library"),
            (TabToolsBtn, "Tools"), (TabSettingsBtn, "Settings")
        };
        foreach (var (btn, tag) in map)
        {
            bool active = string.Equals(_activeNav, tag, StringComparison.OrdinalIgnoreCase);
            if (btn.Content is TextBlock tb)
            {
                tb.Foreground = active ? primary : secondary;
                tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium;
            }
        }
    }

    private void OnNavTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string dest) SwitchDestination(dest);
    }

    private void OnSettingsNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string page) SwitchSettingsPage(page);
    }

    private void OnGoLibraryClick(object sender, RoutedEventArgs e) => SwitchDestination("Library");
    private void OnGoToolsClick(object sender, RoutedEventArgs e) => SwitchDestination("Tools");

    // ---- LAUNCHERS ----
    private void OnRegionClick(object sender, RoutedEventArgs e) => RememberAndRunCapture("Region", () => _triggerCapture(CaptureMode.Region));
    private void OnWindowClick(object sender, RoutedEventArgs e) => RememberAndRunCapture("Window", () => _triggerCapture(CaptureMode.Window));
    private void OnFullscreenClick(object sender, RoutedEventArgs e) => RememberAndRunCapture("Fullscreen", _triggerFullscreen);
    private void OnScrollClick(object sender, RoutedEventArgs e) => RememberAndRunCapture("ScrollRegion", () => _triggerCapture(CaptureMode.ScrollRegion));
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
            Title = "Choose an Image to Pin",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp;*.ico"
        };
        if (dlg.ShowDialog(this) == true) _pinRecent(dlg.FileName);
    }

    private void OnOcrFromFileClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose an Image to Extract Text",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.webp"
        };
        if (dlg.ShowDialog(this) == true) _ = RunOcrOnFileAsync(dlg.FileName);
    }

    private async Task RunOcrOnFileAsync(string path)
    {
        try
        {
            var bmp = FrameBitmapBridge.LoadImagePreservingFidelity(path);
            if (bmp is null)
            {
                ShotSenseDialog.Show(this, "Could not open image", $"Unable to read {Path.GetFileName(path)}.", ShotSenseDialogTone.Warning);
                return;
            }
            var frame = FrameBitmapBridge.FromBitmapSource(bmp);
            var res = await OcrService.RecognizeAsync(frame, _settings.PreferredOcrLanguage, _settings.ActiveOcrProfile.Mode);
            new OcrResultWindow(frame, res, _settings, f =>
            {
                new AnnotationEditorWindow(f, null, _settings, ext => _settings.NextOutputPath("Shot", ext), (_, _) => _pinRecent(path), null, _onOpenFilePath).Show();
            }).Show();
        }
        catch (Exception ex)
        {
            AppLogger.Error("OCR", "Failed running OCR on image file", ex);
            ShotSenseDialog.Show(this, "Text extraction failed", ex.Message, ShotSenseDialogTone.Warning);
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
        if (_hotkeyBoxes.TryGetValue("QuickMenu", out var box)) box.Text = chord;
        QuickMenuChordBadge.Text = $"Active shortcut: {chord}";
        UpdateShortcutConflictUi();
        _onSettingsSaved();
        SettingsSavedLabel.Text = $"Quick Menu set to {chord}";
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.O) { e.Handled = true; _onOpenFile(); return; }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            string? target = key switch { Key.D1 => "Home", Key.D2 => "Studio", Key.D3 => "Library", Key.D4 => "Tools", Key.D5 => "Settings", _ => null };
            if (target is not null) { SwitchDestination(target); e.Handled = true; }
        }
    }

    private void OnWindowDragOver(object sender, System.Windows.DragEventArgs e)
    {
        bool hasFiles = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop);
        e.Effects = hasFiles ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        DropOverlay.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnWindowDragLeave(object sender, System.Windows.DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private void OnWindowDrop(object sender, System.Windows.DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) &&
            e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files) _onOpenFilePath(file);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_settings.SaveFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", _settings.SaveFolder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShotSenseDialog.Show(this, "Could not open folder", ex.Message, ShotSenseDialogTone.Warning);
        }
    }

    private void OnOpenLogsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppLogger.DefaultLogDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", AppLogger.DefaultLogDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShotSenseDialog.Show(this, "Could not open logs folder", ex.Message, ShotSenseDialogTone.Warning);
        }
    }

    private void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = _settings.SaveFolder };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            SaveFolderBox.Text = dlg.SelectedPath;
            UpdateStorageValidation();
        }
    }

    private void OnResetHotkeysClick(object sender, RoutedEventArgs e)
    {
        _settings.Hotkeys = AppSettings.CreateDefaultHotkeys();
        BuildHotkeyInputs(ShortcutSearchBox.Text);
        SettingsSavedLabel.Text = "Shortcuts reset — click Save changes to apply.";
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

    private void UpdateGlassTransparencyLabel(int pct) =>
        GlassTransparencyLabel.Text = pct switch { 0 => "Opaque", 100 => "Transparent", _ => $"{pct}%" };

    private void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!DisplayTopology.ValidateSaveFolder(SaveFolderBox.Text, out string? folderErr, out _))
        {
            ShotSenseDialog.Show(this, "Invalid save folder", folderErr ?? "Choose a valid folder.", ShotSenseDialogTone.Warning);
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
                if (role == "Annotation") _settings.DefaultAnnotationColor = hex;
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
        if (!string.IsNullOrWhiteSpace(UpdateRepoBox.Text)) _settings.UpdateRepo = UpdateRepoBox.Text.Trim();
        if (int.TryParse((DelayBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out int delay)) _settings.CaptureDelaySeconds = delay;
        if (int.TryParse((CountdownBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out int countdown)) _settings.RecordingCountdownSeconds = countdown;

        StartupRegistrationService.SetRegistered(_settings.LaunchAtStartup);
        ThemeService.Apply(_settings);
        _onSettingsSaved();
        UpdateHeaderSubtitle();
        UpdateShortcutConflictUi();
        UpdateStorageValidation();
        SettingsSavedLabel.Text = "Saved";
        SetStatus("Settings saved");
    }

    public void NotifyUpdateAvailable(UpdateCheckResult result)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (result.UpdateAvailable && result.LatestRelease is { } rel)
            {
                _pendingUpdate = rel;
                UpdateBannerText.Text = $"ShotSense v{rel.NormalizedVersion} is ready to install";
                UpdateBanner.Visibility = Visibility.Visible;
                UpdateStatusText.Text = $"Version {rel.NormalizedVersion} is available.";
                BtnInstallUpdate.Visibility = Visibility.Visible;
            }
        });
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        BtnCheckUpdates.IsEnabled = false;
        UpdateStatusText.Text = "Checking for updates...";
        try
        {
            var res = await _checkForUpdates();
            if (res.ErrorMessage is not null) UpdateStatusText.Text = $"Check failed: {res.ErrorMessage}";
            else if (res.UpdateAvailable && res.LatestRelease is not null) NotifyUpdateAvailable(res);
            else { UpdateStatusText.Text = $"You're up to date (v{res.CurrentVersion})."; BtnInstallUpdate.Visibility = Visibility.Collapsed; }
        }
        finally { BtnCheckUpdates.IsEnabled = true; }
    }

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is null) return;
        BtnBannerUpdate.IsEnabled = false;
        BtnInstallUpdate.IsEnabled = false;
        UpdateBannerProgress.Visibility = Visibility.Visible;
        UpdateSettingsProgress.Visibility = Visibility.Visible;
        var progress = new Progress<double>(p => { UpdateBannerProgress.Value = p; UpdateSettingsProgress.Value = p; });
        try { await _downloadAndInstallUpdate(_pendingUpdate, progress); }
        catch (Exception ex)
        {
            AppLogger.Error("Updater", "Update failed", ex);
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
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object sender, RoutedEventArgs e) { if (_settings.MinimizeToTrayOnClose) Hide(); else System.Windows.Application.Current.Shutdown(); }
}
