using System.Windows.Media;
using Microsoft.Win32;
using ShotSense.Core.Settings;

namespace ShotSense.App.Services;

/// <summary>
/// Evaluates whether Liquid Glass (DWM Mica/Acrylic + HLSL GPU shader blur/refraction) should be active,
/// or gracefully downgrade to crisp opaque solid surfaces on older Windows, high contrast,
/// reduced transparency, or weak/software GPUs.
/// </summary>
public static class GlassCapabilityService
{
    public static bool IsWindows11OrNewer => Environment.OSVersion.Version.Build >= 22000;
    public static bool SupportsSystemBackdrop => Environment.OSVersion.Version.Build >= 22621;

    public static bool SystemTransparencyEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (key?.GetValue("EnableTransparency") is int val)
                    return val != 0;
            }
            catch { }
            return true;
        }
    }

    public static bool HasHardwareRenderingTier => (RenderCapability.Tier >> 16) >= 2;

    public static bool ShouldUseGlass(AppSettings settings)
    {
        if (System.Windows.SystemParameters.HighContrast)
            return false;

        if (string.Equals(settings.GlassMode, "Solid", StringComparison.OrdinalIgnoreCase))
            return false;

        if (string.Equals(settings.GlassMode, "Glass", StringComparison.OrdinalIgnoreCase))
            return HasHardwareRenderingTier;

        // Auto mode
        return IsWindows11OrNewer && SystemTransparencyEnabled && HasHardwareRenderingTier;
    }

    public static string GetStatusSummary(AppSettings settings)
    {
        if (System.Windows.SystemParameters.HighContrast) return "Solid (High Contrast)";
        if (string.Equals(settings.GlassMode, "Solid", StringComparison.OrdinalIgnoreCase)) return "Solid (User setting)";
        if (!HasHardwareRenderingTier) return "Solid (Software GPU fallback)";
        if (!SystemTransparencyEnabled && !string.Equals(settings.GlassMode, "Glass", StringComparison.OrdinalIgnoreCase))
            return "Solid (Reduced Transparency)";
        return SupportsSystemBackdrop ? "Liquid Glass (DWM + HLSL)" : "Frosted Glass (HLSL)";
    }
}
