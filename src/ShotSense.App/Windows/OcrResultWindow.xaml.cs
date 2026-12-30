using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    public OcrResultWindow(CaptureFrame frame, OcrExtractionResult initialResult, AppSettings settings, Action<CaptureFrame>? onOpenInStudio = null)
    {
        InitializeComponent();
        _frame = frame;
        _settings = settings;
        _onOpenInStudio = onOpenInStudio;

        foreach (var lang in OcrService.GetAvailableLanguages())
            LanguageBox.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Tag });

        var match = LanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, initialResult.LanguageTag, StringComparison.OrdinalIgnoreCase));
        LanguageBox.SelectedItem = match ?? LanguageBox.Items.OfType<ComboBoxItem>().FirstOrDefault();

        BtnEdit.Visibility = onOpenInStudio is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyResult(initialResult);
        _initializing = false;

        Loaded += (_, _) => WindowBackdropService.Apply(this, BackdropKind.TransientAcrylic, _settings, excludeFromCapture: true);
    }

    private void ApplyResult(OcrExtractionResult result)
    {
        bool empty = string.IsNullOrWhiteSpace(result.FullText);
        ResultTextBox.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        EmptyStatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        BtnCopyAll.IsEnabled = !empty;

        ResultTextBox.Text = result.FullText;
        int words = result.Lines.Sum(l => l.Words.Count);
        string wordNoun = words == 1 ? "word" : "words";
        string modeLabel = _settings.ActiveOcrProfile.ShortLabel;
        MetaText.Text = empty
            ? $"0 words · {result.LanguageTag} · {modeLabel}"
            : $"{words} {wordNoun} · {result.FullText.Length} chars · {result.LanguageTag} · {modeLabel}";
        StatusText.Text = empty ? string.Empty : "Ready to copy";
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
            StatusText.Text = ex.Message;
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ResultTextBox.Text)) return;
        System.Windows.Clipboard.SetText(ResultTextBox.Text);
        StatusText.Text = "Copied to clipboard";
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
            StatusText.Text = ex.Message;
        }
    }

    private void OnOpenImageClick(object sender, RoutedEventArgs e) => _onOpenInStudio?.Invoke(_frame);
    private void OnDrag(object sender, MouseButtonEventArgs e) => DragMove();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
