using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShotSense.App.Rendering;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public sealed record RecentCaptureEntry(
    string FilePath,
    string Kind, // "PNG" | "MP4" | "GIF"
    DateTime Timestamp,
    BitmapSource? Thumbnail);

public partial class MainHubWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Func<string> _getBackendName;
    private readonly Action<CaptureMode> _triggerCapture;
    private readonly Action _triggerFullscreen;
    private readonly Action _triggerRuler;
    private readonly Action _triggerPicker;
    private readonly Action<string> _openRecent;
    private readonly Action<string> _pinRecent;
    private readonly Action<string> _copyRecent;
    private readonly Action<string> _deleteRecent;
    private readonly Action _saveSettings;

    public MainHubWindow(
        AppSettings settings,
        Func<string> getBackendName,
        Action<CaptureMode> triggerCapture,
        Action triggerFullscreen,
        Action triggerRuler,
        Action triggerPicker,
        Action<string> openRecent,
        Action<string> pinRecent,
        Action<string> copyRecent,
        Action<string> deleteRecent,
        Action saveSettings)
    {
        InitializeComponent();

        _settings = settings;
        _getBackendName = getBackendName;
        _triggerCapture = triggerCapture;
        _triggerFullscreen = triggerFullscreen;
        _triggerRuler = triggerRuler;
        _triggerPicker = triggerPicker;
        _openRecent = openRecent;
        _pinRecent = pinRecent;
        _copyRecent = copyRecent;
        _deleteRecent = deleteRecent;
        _saveSettings = saveSettings;

        BackendBadgeText.Text = getBackendName().Contains("DXGI") ? "DXGI D3D11" : "GDI FALLBACK";
        LoadSettingsUi();
        HighlightActiveTab(isCapture: true);

        foreach (var tile in new[] { TileRegion, TileWindow, TileFullscreen, TileScroll, TileRecordMp4, TileRecordGif, TileOcr, TileRuler, TilePicker })
            SpringAnimator.Shared.AttachHoverSpring(tile, 1.028);

        Loaded += (_, _) => SpringAnimator.Shared.SpringPopIn(RootCard, 0.94, 18, 0, Core.Physics.SpringConfig.Gentle);
    }

    public void SetStatus(string text)
    {
        Dispatcher.BeginInvoke(() => FooterStatusText.Text = text);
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
                    Width = 148,
                    Margin = new Thickness(0, 0, 10, 0),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 30, 46)),
                    BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(39, 52, 74)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(7),
                    Cursor = System.Windows.Input.Cursors.Hand
                };

                var stack = new StackPanel();
                var previewHost = new Border
                {
                    Height = 76,
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(11, 15, 24)),
                    ClipToBounds = true
                };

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
                    previewHost.Child = new TextBlock
                    {
                        Text = entry.Kind,
                        Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)),
                        FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                        FontWeight = FontWeights.Bold,
                        FontSize = 15,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }

                previewHost.MouseLeftButtonDown += (_, _) => _openRecent(entry.FilePath);
                stack.Children.Add(previewHost);

                var labelRow = new Grid { Margin = new Thickness(1, 6, 1, 4) };
                labelRow.Children.Add(new TextBlock
                {
                    Text = $"{entry.Kind} • {entry.Timestamp:HH:mm:ss}",
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                    FontSize = 10,
                    FontFamily = new System.Windows.Media.FontFamily("Consolas")
                });
                stack.Children.Add(labelRow);

                var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                if (entry.Kind == "PNG")
                {
                    actions.Children.Add(MakeMiniAction("Copy", () => _copyRecent(entry.FilePath)));
                    actions.Children.Add(MakeMiniAction("Pin", () => _pinRecent(entry.FilePath)));
                }
                else
                {
                    actions.Children.Add(MakeMiniAction("Open", () => _openRecent(entry.FilePath)));
                }
                actions.Children.Add(MakeMiniAction("Del", () => _deleteRecent(entry.FilePath)));
                stack.Children.Add(actions);

                card.Child = stack;
                RecentStripPanel.Children.Add(card);
            }
        });
    }

    private static Button MakeMiniAction(string text, Action onClick)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 10,
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 0, 4, 0),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void LoadSettingsUi()
    {
        SaveFolderBox.Text = _settings.SaveFolder;
        ChkFloatingToolbar.IsChecked = _settings.ShowFloatingToolbar;
        ChkAutoCopy.IsChecked = _settings.AutoCopyToClipboard;
        ChkIncludeCursor.IsChecked = _settings.IncludeCursorInRecordings;
        ChkGifDither.IsChecked = _settings.EnableGifDithering;
        ChkMinimizeToTray.IsChecked = _settings.MinimizeToTrayOnClose;

        SelectComboValue(Mp4FpsBox, _settings.Mp4Fps.ToString());
        SelectComboValue(GifFpsBox, _settings.GifFps.ToString());
        SelectComboValue(DelayBox, _settings.CaptureDelaySeconds.ToString());
    }

    private static void SelectComboValue(ComboBox box, string value)
    {
        var match = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Content?.ToString() == value);
        box.SelectedItem = match ?? box.Items.OfType<ComboBoxItem>().FirstOrDefault();
    }

    private void HighlightActiveTab(bool isCapture)
    {
        CaptureTabView.Visibility = isCapture ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabView.Visibility = isCapture ? Visibility.Collapsed : Visibility.Visible;

        TabCaptureBtn.BorderBrush = new SolidColorBrush(isCapture ? System.Windows.Media.Color.FromRgb(56, 189, 248) : System.Windows.Media.Color.FromRgb(40, 52, 73));
        TabSettingsBtn.BorderBrush = new SolidColorBrush(!isCapture ? System.Windows.Media.Color.FromRgb(56, 189, 248) : System.Windows.Media.Color.FromRgb(40, 52, 73));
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

    private void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SaveFolderBox.Text))
            _settings.SaveFolder = SaveFolderBox.Text.Trim();
        _settings.ShowFloatingToolbar = ChkFloatingToolbar.IsChecked == true;
        _settings.AutoCopyToClipboard = ChkAutoCopy.IsChecked == true;
        _settings.IncludeCursorInRecordings = ChkIncludeCursor.IsChecked == true;
        _settings.EnableGifDithering = ChkGifDither.IsChecked == true;
        _settings.MinimizeToTrayOnClose = ChkMinimizeToTray.IsChecked == true;

        if (int.TryParse((Mp4FpsBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out int mp4Fps))
            _settings.Mp4Fps = mp4Fps;
        if (int.TryParse((GifFpsBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out int gifFps))
            _settings.GifFps = gifFps;
        if (int.TryParse((DelayBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), out int delay))
            _settings.CaptureDelaySeconds = delay;

        _saveSettings();
        SettingsSavedLabel.Text = "Saved!";
        SetStatus("Preferences saved.");
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e) => DragMove();
    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_settings.MinimizeToTrayOnClose)
            Hide();
        else
            System.Windows.Application.Current.Shutdown();
    }
}
