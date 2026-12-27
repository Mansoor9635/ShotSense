using System.Diagnostics;
using System.Text;
using ShotSense.Core.Native;

namespace ShotSense.Core.Capture;

public sealed record WindowTarget(
    nint Handle,
    string Title,
    string ProcessName,
    string ClassName,
    Win32Native.RECT Bounds);

/// <summary>
/// Enumerates visible, non-cloaked top-level desktop windows in Z-order using DWM extended frame bounds
/// so hovering highlights exact shadow-free window rectangles during Window/Region capture.
/// </summary>
public static class WindowEnumerator
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Windows.UI.Core.CoreWindow",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "DV2ControlHost",
        "MsgrIMEWindowClass",
        "SysShadow"
    };

    public static IReadOnlyList<WindowTarget> EnumerateVisibleWindows(nint? excludeHandle = null)
    {
        var results = new List<WindowTarget>();
        nint shellHwnd = Win32Native.GetShellWindow();
        uint currentPid = (uint)Environment.ProcessId;
        var virtualBounds = Win32Native.GetVirtualScreenBounds();

        Win32Native.EnumWindows((hwnd, _) =>
        {
            if (hwnd == shellHwnd || (excludeHandle.HasValue && hwnd == excludeHandle.Value))
                return true;

            if (!Win32Native.IsWindowVisible(hwnd) || Win32Native.IsIconic(hwnd))
                return true;

            if (Win32Native.IsWindowCloaked(hwnd))
                return true;

            Win32Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == currentPid)
                return true;

            int exStyle = Win32Native.GetWindowLongW(hwnd, Win32Native.GWL_EXSTYLE);
            if ((exStyle & Win32Native.WS_EX_TOOLWINDOW) != 0)
                return true;

            if (!Win32Native.TryGetExtendedFrameBounds(hwnd, out var bounds))
                return true;

            if (bounds.Width < 32 || bounds.Height < 32)
                return true;

            // Clamp to virtual screen area
            int left = Math.Max(bounds.Left, virtualBounds.Left);
            int top = Math.Max(bounds.Top, virtualBounds.Top);
            int right = Math.Min(bounds.Right, virtualBounds.Right);
            int bottom = Math.Min(bounds.Bottom, virtualBounds.Bottom);
            if (right - left < 32 || bottom - top < 32)
                return true;

            var classSb = new StringBuilder(128);
            Win32Native.GetClassNameW(hwnd, classSb, classSb.Capacity);
            string className = classSb.ToString();
            if (IgnoredClasses.Contains(className))
                return true;

            int titleLen = Win32Native.GetWindowTextLengthW(hwnd);
            if (titleLen <= 0)
                return true;

            var titleSb = new StringBuilder(titleLen + 2);
            Win32Native.GetWindowTextW(hwnd, titleSb, titleSb.Capacity);
            string title = titleSb.ToString().Trim();
            if (string.IsNullOrEmpty(title))
                return true;

            string processName = string.Empty;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                processName = proc.ProcessName;
            }
            catch
            {
                // Process may have exited or denied access
            }

            results.Add(new WindowTarget(
                hwnd,
                title,
                processName,
                className,
                new Win32Native.RECT { Left = left, Top = top, Right = right, Bottom = bottom }));

            return true;
        }, 0);

        return results;
    }

    public static WindowTarget? FindWindowAt(IReadOnlyList<WindowTarget> windows, int screenX, int screenY)
    {
        // EnumWindows returns top-to-bottom Z-order, so first hit is topmost visible window
        for (int i = 0; i < windows.Count; i++)
        {
            if (windows[i].Bounds.Contains(screenX, screenY))
                return windows[i];
        }
        return null;
    }
}
