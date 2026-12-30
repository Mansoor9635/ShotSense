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

    public static TimeSpan FastDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(150);
    public static TimeSpan StandardDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(200);
    public static TimeSpan EnterDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(220);
    public static TimeSpan ConfirmDuration => ShouldReduceMotion ? TimeSpan.Zero : TimeSpan.FromMilliseconds(240);

    public static void SyncFromSettings(AppSettings settings)
    {
        OverrideMode = settings.MotionMode;
    }
}
