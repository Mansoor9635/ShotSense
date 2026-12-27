using Microsoft.Win32;
using ShotSense.Core.Settings;

namespace ShotSense.App.Services;

/// <summary>
/// Live theme switcher supporting System, Light, Dark, and automatic High-Contrast override.
/// Swaps only the active color-token dictionary so every window updates instantly without restart.
/// </summary>
public static class ThemeService
{
    private static readonly Uri DarkUri = new("Theme/Theme.Dark.xaml", UriKind.Relative);
    private static readonly Uri LightUri = new("Theme/Theme.Light.xaml", UriKind.Relative);
    private static readonly Uri HighContrastUri = new("Theme/Theme.HighContrast.xaml", UriKind.Relative);

    public static bool IsDarkActive { get; private set; } = true;
    public static event Action? ThemeChanged;

    public static bool SystemPrefersDark
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("AppsUseLightTheme") is int val)
                    return val == 0;
            }
            catch { }
            return true;
        }
    }

    public static void Apply(AppSettings settings)
    {
        var app = System.Windows.Application.Current;
        if (app is null) return;

        Uri target;
        if (System.Windows.SystemParameters.HighContrast)
        {
            target = HighContrastUri;
            IsDarkActive = true;
        }
        else if (string.Equals(settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase))
        {
            target = LightUri;
            IsDarkActive = false;
        }
        else if (string.Equals(settings.ThemeMode, "Dark", StringComparison.OrdinalIgnoreCase))
        {
            target = DarkUri;
            IsDarkActive = true;
        }
        else
        {
            IsDarkActive = SystemPrefersDark;
            target = IsDarkActive ? DarkUri : LightUri;
        }

        var dicts = app.Resources.MergedDictionaries;
        // Find existing theme dict and replace it atomically (keeping Base, Icons, Controls intact!)
        int existingIndex = -1;
        for (int i = 0; i < dicts.Count; i++)
        {
            string? src = dicts[i].Source?.OriginalString;
            if (src is not null && src.Contains("Theme.", StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        var loaded = new System.Windows.ResourceDictionary { Source = target };
        if (existingIndex >= 0)
            dicts[existingIndex] = loaded;
        else
            dicts.Insert(Math.Min(1, dicts.Count), loaded);

        MotionPolicy.SyncFromSettings(settings);
        ThemeChanged?.Invoke();
    }
}
