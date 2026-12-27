using System.Windows;
using System.Windows.Interop;
using ShotSense.Core.Native;
using ShotSense.Core.Settings;

namespace ShotSense.App.Services;

public enum BackdropKind
{
    None,
    Mica,             // DWMSBT_MAINWINDOW — Hub & Studio Editor
    TransientAcrylic, // DWMSBT_TRANSIENTWINDOW — HUDs, Popovers, Menus, OCR Card
    MicaAlt           // DWMSBT_TABBEDWINDOW
}

/// <summary>
/// Applies native Windows 11 DWM backdrop materials, rounded corners, dark/light chrome sync,
/// capture exclusion (WDA_EXCLUDEFROMCAPTURE), and click-through toggling.
/// Safely no-ops / falls back on older Windows or High Contrast.
/// </summary>
public static class WindowBackdropService
{
    internal static bool SuppressCaptureExclusion { get; set; }

    public static void Apply(Window window, BackdropKind kind, AppSettings settings, bool excludeFromCapture = true)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;

        // Always keep ShotSense's own UI out of screenshots & recordings when enabled!
        if (!SuppressCaptureExclusion && excludeFromCapture && settings.ExcludeOwnUiFromCapture)
            Win32Native.SetWindowDisplayAffinity(hwnd, Win32Native.WDA_EXCLUDEFROMCAPTURE);
        else
            Win32Native.SetWindowDisplayAffinity(hwnd, Win32Native.WDA_NONE);

        // Sync dark/light window frame mode with current theme
        int useDark = ThemeService.IsDarkActive ? 1 : 0;
        Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

        // Hardware rounded corners on Windows 11 (zero software drop-shadow cost).
        // Skip DWM rounding/borders on transparent layered popups so Windows never draws a rectangular frame behind rounded UI.
        if (GlassCapabilityService.IsWindows11OrNewer)
        {
            if (kind == BackdropKind.None && window.AllowsTransparency)
            {
                int noRound = Win32Native.DWMWCP_DONOTROUND;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref noRound, sizeof(int));
                int noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_BORDER_COLOR, ref noBorder, sizeof(int));
            }
            else
            {
                int corner = Win32Native.DWMWCP_ROUND;
                Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            }
        }

        // System backdrop material (or clean solid fallback)
        if (GlassCapabilityService.SupportsSystemBackdrop)
        {
            int backdrop = (!GlassCapabilityService.ShouldUseGlass(settings) || kind == BackdropKind.None)
                ? Win32Native.DWMSBT_NONE
                : kind switch
                {
                    BackdropKind.Mica => Win32Native.DWMSBT_MAINWINDOW,
                    BackdropKind.TransientAcrylic => Win32Native.DWMSBT_TRANSIENTWINDOW,
                    BackdropKind.MicaAlt => Win32Native.DWMSBT_TABBEDWINDOW,
                    _ => Win32Native.DWMSBT_NONE
                };
            Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        }
    }

    public static void SetExcludedFromCapture(Window window, bool exclude)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != 0)
            Win32Native.SetWindowDisplayAffinity(hwnd, (!SuppressCaptureExclusion && exclude) ? Win32Native.WDA_EXCLUDEFROMCAPTURE : Win32Native.WDA_NONE);
    }

    public static void SetClickThrough(Window window, bool enable)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        int ex = Win32Native.GetWindowLongW(hwnd, Win32Native.GWL_EXSTYLE);
        if (enable)
            ex |= Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_LAYERED;
        else
            ex &= ~Win32Native.WS_EX_TRANSPARENT;
        Win32Native.SetWindowLongW(hwnd, Win32Native.GWL_EXSTYLE, ex);
    }
}
