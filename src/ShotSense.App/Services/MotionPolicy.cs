using ShotSense.Core.Settings;

namespace ShotSense.App.Services;

/// <summary>
/// Central reduced-motion gate honouring Windows accessibility ClientAreaAnimation
/// and the user's ShotSense MotionMode setting.
/// </summary>
public static class MotionPolicy
{
    public static string OverrideMode { get; set; } = "Auto"; // Auto | Reduced

    public static bool ShouldReduceMotion
    {
        get
        {
            if (string.Equals(OverrideMode, "Reduced", StringComparison.OrdinalIgnoreCase))
                return true;

            return !System.Windows.SystemParameters.ClientAreaAnimation ||
                   System.Windows.SystemParameters.HighContrast;
        }
    }

    public static TimeSpan ImmediateDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(90);
    public static TimeSpan HoverDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(120);
    public static TimeSpan SelectionDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(150);
    public static TimeSpan PanelDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(190);
    public static TimeSpan NavDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(210);
    public static TimeSpan DialogDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(200);
    public static TimeSpan FastDuration => SelectionDuration;
    public static TimeSpan StandardDuration => PanelDuration;
    public static TimeSpan EnterDuration => NavDuration;
    public static TimeSpan ConfirmDuration => DialogDuration;

    public static void SyncFromSettings(AppSettings settings)
    {
        OverrideMode = settings.MotionMode;
    }
}
