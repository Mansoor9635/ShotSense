using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShotSense.App.Rendering;
using ShotSense.Core.Capture;
using ShotSense.Core.Ocr;
using ShotSense.Core.Physics;

namespace ShotSense.App.Windows;

public partial class OcrResultWindow : Window
{
    private readonly CaptureFrame _frame;
    private readonly Action<CaptureFrame>? _onOpenInStudio;
    private readonly IReadOnlyList<(string Tag, string DisplayName)> _languages;
    private bool _initializing = true;

    public OcrResultWindow(CaptureFrame frame, OcrExtractionResult initialResult, Action<CaptureFrame>? onOpenInStudio = null)
    {
        InitializeComponent();
        _frame = frame;
        _onOpenInStudio = onOpenInStudio;
        _languages = OcrService.GetAvailableLanguages();

        foreach (var lang in _languages)
            LanguageBox.Items.Add(new ComboBoxItem { Content = lang.DisplayName, Tag = lang.Tag });

        var match = LanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, initialResult.LanguageTag, StringComparison.OrdinalIgnoreCase));
        LanguageBox.SelectedItem = match ?? LanguageBox.Items.OfType<ComboBoxItem>().FirstOrDefault();

        BtnEdit.Visibility = onOpenInStudio is null ? Visibility.Collapsed : Visibility.Visible;
        ApplyResult(initialResult);
        _initializing = false;

        Loaded += (_, _) => SpringAnimator.Shared.SpringPopIn(Card, 0.86, 18, 0, SpringConfig.FloatingToolbar);
    }

    private void ApplyResult(OcrExtractionResult result)
    {
        ResultTextBox.Text = result.FullText;
        int words = result.Lines.Sum(l => l.Words.Count);
        MetaText.Text = $"{words} words  •  {result.FullText.Length} chars  •  {result.LanguageTag}";
        StatusText.Text = string.IsNullOrWhiteSpace(result.FullText) ? "No readable text found." : "Ready — copied automatically.";
        if (!string.IsNullOrWhiteSpace(result.FullText))
            System.Windows.Clipboard.SetText(result.FullText);
    }

    private async void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || LanguageBox.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
            return;

        StatusText.Text = $"Re-scanning with {tag}...";
        try
        {
            var result = await OcrService.RecognizeAsync(_frame, tag);
            ApplyResult(result);
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        System.Windows.Clipboard.SetText(ResultTextBox.Text);
        StatusText.Text = "Copied to clipboard!";
    }

    private void OnOpenImageClick(object sender, RoutedEventArgs e) => _onOpenInStudio?.Invoke(_frame);
    private void OnDrag(object sender, MouseButtonEventArgs e) => DragMove();
    private void OnCloseClick(object sender, RoutedEventArgs e) => SpringAnimator.Shared.SpringPopOut(Card, Close);
}
