using System.Runtime.InteropServices;
using ShotSense.Core.Native;

namespace ShotSense.Core.Capture;

public readonly record struct MonitorBoundsInfo(
    Win32Native.RECT MonitorRect,
    Win32Native.RECT WorkRect,
    double DpiScaleX,
    double DpiScaleY);

/// <summary>
/// Per-monitor aware geometry helpers handling mixed DPI, negative coordinates, and taskbar work areas.
/// </summary>
public static class DisplayTopology
{
    public static MonitorBoundsInfo GetMonitorInfoForRect(Win32Native.RECT rect)
    {
        var r = rect;
        nint hMon = Win32Native.MonitorFromRect(ref r, Win32Native.MONITOR_DEFAULTTONEAREST);
        return ReadMonitorInfo(hMon);
    }

    public static MonitorBoundsInfo GetMonitorInfoForPoint(int screenX, int screenY)
    {
        nint hMon = Win32Native.MonitorFromPoint(new Win32Native.POINT { X = screenX, Y = screenY }, Win32Native.MONITOR_DEFAULTTONEAREST);
        return ReadMonitorInfo(hMon);
    }

    private static MonitorBoundsInfo ReadMonitorInfo(nint hMon)
    {
        var info = new Win32Native.MONITORINFO { cbSize = Marshal.SizeOf<Win32Native.MONITORINFO>() };
        if (hMon != 0 && Win32Native.GetMonitorInfoW(hMon, ref info))
        {
            double sx = 1.0, sy = 1.0;
            if (Win32Native.GetDpiForMonitor(hMon, 0, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
            {
                sx = dpiX / 96.0;
                sy = dpiY / 96.0;
            }
            return new MonitorBoundsInfo(info.rcMonitor, info.rcWork, sx, sy);
        }

        var v = Win32Native.GetVirtualScreenBounds();
        return new MonitorBoundsInfo(v, v, 1.0, 1.0);
    }

    /// <summary>
    /// Clamps a physical-pixel rectangle cleanly inside the target monitor work area without clipping edges.
    /// </summary>
    public static (int X, int Y) ClampIntoWorkArea(int desiredX, int desiredY, int width, int height, Win32Native.RECT workArea, int margin = 8)
    {
        int minX = workArea.Left + margin;
        int minY = workArea.Top + margin;
        int maxX = Math.Max(minX, workArea.Right - width - margin);
        int maxY = Math.Max(minY, workArea.Bottom - height - margin);
        return (Math.Clamp(desiredX, minX, maxX), Math.Clamp(desiredY, minY, maxY));
    }

    /// <summary>
    /// Parses a human-readable hotkey string such as "Ctrl+Shift+S" into Win32 modifiers and VK code.
    /// </summary>
    public static bool TryParseHotkey(string? text, out uint modifiers, out uint virtualKey)
    {
        modifiers = Win32Native.MOD_NOREPEAT;
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var raw in parts)
        {
            string p = raw.ToUpperInvariant();
            switch (p)
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= Win32Native.MOD_CONTROL;
                    break;
                case "SHIFT":
                    modifiers |= Win32Native.MOD_SHIFT;
                    break;
                case "ALT":
                    modifiers |= Win32Native.MOD_ALT;
                    break;
                case "WIN":
                case "WINDOWS":
                    modifiers |= Win32Native.MOD_WIN;
                    break;
                default:
                    if (p.Length == 1 && char.IsAsciiLetterOrDigit(p[0]))
                    {
                        virtualKey = p[0];
                    }
                    else if (p.StartsWith('F') && int.TryParse(p[1..], out int fn) && fn is >= 1 and <= 24)
                    {
                        virtualKey = (uint)(0x6F + fn); // VK_F1 = 0x70
                    }
                    else if (p is "PRTSC" or "PRINTSCREEN" or "SNAPSHOT")
                    {
                        virtualKey = 0x2C; // VK_SNAPSHOT
                    }
                    else
                    {
                        return false;
                    }
                    break;
            }
        }
        return virtualKey != 0;
    }

    /// <summary>
    /// Detects duplicate non-empty hotkey chords inside ShotSense settings.
    /// </summary>
    public static IReadOnlyList<(string Chord, IReadOnlyList<string> Actions)> FindHotkeyConflicts(
        IReadOnlyDictionary<string, string> hotkeys)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (action, chord) in hotkeys)
        {
            string trimmed = (chord ?? string.Empty).Trim();
            if (trimmed.Length == 0) continue;
            if (!groups.TryGetValue(trimmed, out var list))
            {
                list = [];
                groups[trimmed] = list;
            }
            list.Add(action);
        }

        return groups
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => (kv.Key, (IReadOnlyList<string>)kv.Value))
            .ToList();
    }

    /// <summary>
    /// Clamps a DIP floating bubble position inside the visible work area so it never strands off-screen.
    /// </summary>
    public static (double Left, double Top) ClampBubblePosition(
        double desiredLeft,
        double desiredTop,
        double bubbleWidth,
        double bubbleHeight,
        double workLeft,
        double workTop,
        double workRight,
        double workBottom,
        double margin = 6)
    {
        double minX = workLeft + margin;
        double minY = workTop + margin;
        double maxX = Math.Max(minX, workRight - bubbleWidth - margin);
        double maxY = Math.Max(minY, workBottom - bubbleHeight - margin);
        return (Math.Clamp(desiredLeft, minX, maxX), Math.Clamp(desiredTop, minY, maxY));
    }

    /// <summary>
    /// Validates that a save folder path is syntactically valid, accessible, and optionally reports free space.
    /// </summary>
    public static bool ValidateSaveFolder(string? path, out string? error, out long? freeBytes)
    {
        error = null;
        freeBytes = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Save folder cannot be empty.";
            return false;
        }

        try
        {
            string trimmed = path.Trim();
            if (trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                error = "Path contains invalid characters.";
                return false;
            }

            string full = Path.GetFullPath(trimmed);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
            {
                error = $"Drive or location \"{root}\" is not available.";
                return false;
            }

            if (!string.IsNullOrEmpty(root))
            {
                try
                {
                    var di = new DriveInfo(root);
                    if (di.IsReady)
                        freeBytes = di.AvailableFreeSpace;
                }
                catch { }
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
