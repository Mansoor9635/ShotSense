using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using ShotSense.App.Rendering;
using ShotSense.App.Services;
using ShotSense.Core.Physics;

namespace ShotSense.App.Windows;

public enum ShotSenseDialogTone
{
    Info,
    Warning,
    Error,
    Question
}

public enum ShotSenseDialogResult
{
    Primary,
    Secondary,
    Cancel
}

/// <summary>
/// Cohesive themed modal dialog replacing raw Win32 MessageBox across ShotSense.
/// Fully keyboard accessible (Enter = Primary, Esc = Cancel) and reduced-motion aware.
/// </summary>
public partial class ShotSenseDialog : Window
{
    public ShotSenseDialogResult Outcome { get; private set; } = ShotSenseDialogResult.Cancel;
    public string InputValue => InputBox.Text;

    public ShotSenseDialog(
        string title,
        string message,
        ShotSenseDialogTone tone = ShotSenseDialogTone.Info,
        string primaryLabel = "OK",
        string? secondaryLabel = null,
        string? cancelLabel = null)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;

        BtnPrimary.Content = primaryLabel;
        AutomationProperties.SetName(BtnPrimary, primaryLabel);

        if (!string.IsNullOrEmpty(secondaryLabel))
        {
            BtnSecondary.Content = secondaryLabel;
            BtnSecondary.Visibility = Visibility.Visible;
            AutomationProperties.SetName(BtnSecondary, secondaryLabel);
        }

        if (!string.IsNullOrEmpty(cancelLabel))
        {
            BtnCancel.Content = cancelLabel;
            BtnCancel.Visibility = Visibility.Visible;
            AutomationProperties.SetName(BtnCancel, cancelLabel);
        }

        ApplyTone(tone);
        Loaded += (_, _) =>
        {
            WindowBackdropService.Apply(this, BackdropKind.None, new ShotSense.Core.Settings.AppSettings(), excludeFromCapture: false);
            if (!MotionPolicy.ShouldReduceMotion && Content is FrameworkElement fe)
                SpringAnimator.Shared.SpringPopIn(fe, 0.94, 8, 0, SpringConfig.Snappy);
            BtnPrimary.Focus();
        };
    }

    private void ApplyTone(ShotSenseDialogTone tone)
    {
        switch (tone)
        {
            case ShotSenseDialogTone.Warning:
                IconGlyph.Text = (string)FindResource("Glyph.Warning");
                IconBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Brush.WarningTint");
                IconGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Warning");
                break;
            case ShotSenseDialogTone.Error:
                IconGlyph.Text = (string)FindResource("Glyph.ErrorCircle");
                IconBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Brush.DangerTint");
                IconGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Danger");
                break;
            case ShotSenseDialogTone.Question:
                IconGlyph.Text = (string)FindResource("Glyph.Info");
                IconBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Brush.AccentTint");
                IconGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Accent");
                break;
            default:
                IconGlyph.Text = (string)FindResource("Glyph.Info");
                IconBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Brush.AccentTint");
                IconGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Accent");
                break;
        }
    }

    public static ShotSenseDialogResult Show(
        Window? owner,
        string title,
        string message,
        ShotSenseDialogTone tone = ShotSenseDialogTone.Info,
        string primaryLabel = "OK",
        string? secondaryLabel = null,
        string? cancelLabel = null)
    {
        var dlg = new ShotSenseDialog(title, message, tone, primaryLabel, secondaryLabel, cancelLabel);
        if (owner is not null && owner.IsLoaded && owner.IsVisible)
            dlg.Owner = owner;
        else
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
        return dlg.Outcome;
    }

    public static string? Prompt(
        Window? owner,
        string title,
        string message,
        string initialValue,
        string primaryLabel = "Save")
    {
        var dlg = new ShotSenseDialog(title, message, ShotSenseDialogTone.Question, primaryLabel, null, "Cancel");
        dlg.InputBox.Visibility = Visibility.Visible;
        dlg.InputBox.Text = initialValue;
        dlg.Loaded += (_, _) =>
        {
            dlg.InputBox.Focus();
            dlg.InputBox.SelectAll();
        };
        if (owner is not null && owner.IsLoaded && owner.IsVisible)
            dlg.Owner = owner;
        else
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
        return dlg.Outcome == ShotSenseDialogResult.Primary ? dlg.InputBox.Text.Trim() : null;
    }

    private void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        Outcome = ShotSenseDialogResult.Primary;
        DialogResult = true;
        Close();
    }

    private void OnSecondaryClick(object sender, RoutedEventArgs e)
    {
        Outcome = ShotSenseDialogResult.Secondary;
        DialogResult = false;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Outcome = ShotSenseDialogResult.Cancel;
        DialogResult = false;
        Close();
    }

    private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Outcome = ShotSenseDialogResult.Cancel;
            DialogResult = false;
            Close();
        }
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
