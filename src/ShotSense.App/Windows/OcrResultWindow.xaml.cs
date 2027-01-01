using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Capture;
using ShotSense.Core.Ocr;
using ShotSense.Core.Settings;

namespace ShotSense.App.Windows;

public partial class OcrResultWindow : Window
{
    private readonly CaptureFrame _frame;
    private readonly AppSettings _settings;
    private readonly Action<CaptureFrame>? _onOpenInStudio;
    private bool _initializing = true;
    private int _lastMatchIndex = -1;
    private bool _previewOpen;

    public OcrResultWindow(CaptureFrame frame, OcrExtractionResult initialResult, AppSettings settings, Action<CaptureFrame>? onOpenInStudio = null)
    {
        InitializeComponent();
        _frame = frame;
        _settings = settings;
        _onOpenInStudio = onOpenInStudio;
        SourcePreviewImage.Source = ShotSense.App.Rendering.FrameBitmapBridge.ToBitmapSource(frame);

        var langs = OcrService.GetAvailableLanguages();
        foreach (var lang in langs)
            LanguageBox.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Tag });

        var match = LanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, initialResult.LanguageTag, StringComparison.OrdinalIgnoreCase));
        LanguageBox.SelectedItem = match ?? LanguageBox.Items.OfType<ComboBoxItem>().FirstOrDefault();

        BtnEdit.Visibility = onOpenInStudio is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyResult(initialResult);
        if (langs.Count == 0)
            ShowEngineErrorState("No Windows OCR language pack installed", "Install a language pack in Windows Settings → Time & language → Language & region.");
        _initializing = false;

        Loaded += (_, _) => WindowBackdropService.Apply(this, BackdropKind.TransientAcrylic, _settings, excludeFromCapture: true);
    }

    private void ApplyResult(OcrExtractionResult result)
    {
        bool empty = string.IsNullOrWhiteSpace(result.FullText);
        ResultTextBox.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyStatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyIcon.Text = (string)FindResource("Glyph.Info");
        EmptyTitle.Text = "No readable text found";
        EmptySubtitle.Text = "Try capturing a tighter region around the text, switching recognition language, or checking Windows Language Packs if a script is missing.";
        BtnCopyAll.IsEnabled = !empty;
        BtnClear.IsEnabled = !empty;
        BtnCopySelected.IsEnabled = false;

        ResultTextBox.Text = result.FullText;
        _lastMatchIndex = -1;
        UpdateSearchCount();
        int words = result.Lines.Sum(l => l.Words.Count);
        string wordNoun = words == 1 ? "word" : "words";
        string modeLabel = _settings.ActiveOcrProfile.ShortLabel;
        MetaText.Text = empty
            ? $"0 words · {result.LanguageTag} · {modeLabel}"
            : $"{words} {wordNoun} · {result.FullText.Length} chars · {result.LanguageTag} · {modeLabel}";
        StatusText.Text = empty ? string.Empty : "Local & offline";
    }

    private void ShowEngineErrorState(string title, string detail)
    {
        ResultTextBox.Visibility = Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Visible;
        EmptyIcon.Text = (string)FindResource("Glyph.Warning");
        EmptyTitle.Text = title;
        EmptySubtitle.Text = detail;
        BtnCopyAll.IsEnabled = false;
        BtnCopySelected.IsEnabled = false;
        StatusText.Text = "Engine error";
    }

    private void UpdateSearchCount()
    {
        string term = SearchBox.Text;
        if (SearchPlaceholder is not null)
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(term) ? Visibility.Visible : Visibility.Collapsed;
        string hay = ResultTextBox.Text;
        if (string.IsNullOrEmpty(term) || string.IsNullOrEmpty(hay))
        {
            SearchCountText.Text = string.Empty;
            BtnFindNext.IsEnabled = false;
            return;
        }
        int count = 0, idx = 0;
        while ((idx = hay.IndexOf(term, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            idx += term.Length;
        }
        SearchCountText.Text = count == 0 ? "0 matches" : $"{count} match{(count == 1 ? "" : "es")}";
        BtnFindNext.IsEnabled = count > 0;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _lastMatchIndex = -1;
        UpdateSearchCount();
    }

    private void OnFindNextClick(object sender, RoutedEventArgs e)
    {
        string term = SearchBox.Text;
        string hay = ResultTextBox.Text;
        if (string.IsNullOrEmpty(term) || string.IsNullOrEmpty(hay)) return;
        int start = _lastMatchIndex + 1;
        if (start >= hay.Length) start = 0;
        int found = hay.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
        if (found < 0 && start > 0)
            found = hay.IndexOf(term, 0, StringComparison.OrdinalIgnoreCase);
        if (found >= 0)
        {
            _lastMatchIndex = found;
            ResultTextBox.Focus();
            ResultTextBox.Select(found, term.Length);
        }
    }

    private void OnResultSelectionChanged(object sender, RoutedEventArgs e) =>
        BtnCopySelected.IsEnabled = ResultTextBox.SelectionLength > 0;

    private void OnCopySelectedClick(object sender, RoutedEventArgs e)
    {
        if (ResultTextBox.SelectionLength == 0) return;
        StatusText.Text = FrameBitmapBridge.TryCopyText(ResultTextBox.SelectedText) ? "Copied selection" : "Clipboard busy — try again";
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        ResultTextBox.Text = string.Empty;
        SearchBox.Text = string.Empty;
        ResultTextBox.Visibility = Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Visible;
        EmptyTitle.Text = "Cleared";
        EmptySubtitle.Text = "Click Retry to re-extract text from the captured image.";
        BtnCopyAll.IsEnabled = false;
        BtnCopySelected.IsEnabled = false;
        BtnClear.IsEnabled = false;
        StatusText.Text = "Cleared";
    }

    private void OnTogglePreviewClick(object sender, RoutedEventArgs e)
    {
        _previewOpen = !_previewOpen;
        PreviewCol.Width = _previewOpen ? new GridLength(196) : new GridLength(0);
        PreviewHost.Visibility = _previewOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || LanguageBox.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
            return;

        StatusText.Text = $"Scanning ({tag})...";
        try
        {
            var result = await OcrService.RecognizeAsync(_frame, tag, _settings.ActiveOcrProfile.Mode);
            ApplyResult(result);
        }
        catch (Exception ex)
        {
            ShotSense.Core.Diagnostics.AppLogger.Error("OCR", $"Language scan failed for {tag}", ex);
            ShowEngineErrorState("OCR scan failed", ex.Message);
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ResultTextBox.Text)) return;
        StatusText.Text = FrameBitmapBridge.TryCopyText(ResultTextBox.Text) ? "Copied all text" : "Clipboard busy — try again";
    }

    private async void OnRetryClick(object sender, RoutedEventArgs e)
    {
        string? tag = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag as string;
        StatusText.Text = "Re-scanning offline...";
        try
        {
            var result = await OcrService.RecognizeAsync(_frame, tag, _settings.ActiveOcrProfile.Mode);
            ApplyResult(result);
        }
        catch (Exception ex)
        {
            ShotSense.Core.Diagnostics.AppLogger.Error("OCR", "Retry scan failed", ex);
            ShowEngineErrorState("OCR scan failed", ex.Message);
        }
    }

    private void OnOpenImageClick(object sender, RoutedEventArgs e) => _onOpenInStudio?.Invoke(_frame);
    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    internal Task TestRetryAsync() => RetryInternalAsync();
    private async Task RetryInternalAsync()
    {
        string? tag = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag as string;
        var result = await OcrService.RecognizeAsync(_frame, tag, _settings.ActiveOcrProfile.Mode);
        ApplyResult(result);
    }
    internal void TestFindNext() => OnFindNextClick(this, new RoutedEventArgs());
    internal void TestClear() => OnClearClick(this, new RoutedEventArgs());
    internal void TestTogglePreview() => OnTogglePreviewClick(this, new RoutedEventArgs());
}
