using System.Windows;
using ShotSense.App.Windows;
using ShotSense.Core.Capture;
using ShotSense.Core.Native;
using ShotSense.Core.Settings;

namespace ShotSense.App.Services;

/// <summary>
/// Manages stacked, non-focus-stealing Liquid Glass toast notifications anchored to the active monitor work area.
/// </summary>
public sealed class ToastService : IDisposable
{
    private const int MaxVisibleToasts = 4;
    private readonly AppSettings _settings;
    private readonly List<ToastWindow> _active = [];

    public ToastService(AppSettings settings)
    {
        _settings = settings;
    }

    public void Show(
        string title,
        string message = "",
        ToastKind kind = ToastKind.Success,
        string? swatchHex = null,
        string? actionLabel = null,
        Action? onAction = null,
        int durationMs = 2800)
    {
        var app = System.Windows.Application.Current;
        if (app is null) return;

        app.Dispatcher.BeginInvoke(() =>
        {
            // Trim oldest toast if stack is full
            while (_active.Count >= MaxVisibleToasts)
            {
                var oldest = _active[0];
                _active.RemoveAt(0);
                oldest.Dismiss();
            }

            ToastWindow? toast = null;
            toast = new ToastWindow(
                _settings,
                title,
                message,
                kind,
                swatchHex,
                actionLabel,
                onAction,
                durationMs,
                closed =>
                {
                    _active.Remove(closed);
                    ReflowStack();
                });

            _active.Add(toast);
            toast.Show();
            ReflowStack();
        });
    }

    private void ReflowStack()
    {
        Win32Native.GetCursorPos(out var pt);
        var mon = DisplayTopology.GetMonitorInfoForPoint(pt.X, pt.Y);
        double dpiX = mon.DpiScaleX > 0 ? mon.DpiScaleX : 1.0;
        double dpiY = mon.DpiScaleY > 0 ? mon.DpiScaleY : 1.0;

        double rightDip = mon.WorkRect.Right / dpiX;
        double bottomDip = mon.WorkRect.Bottom / dpiY;
        double yCursor = bottomDip - 14;

        // Stack newest at the bottom, older sliding upward cleanly
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var win = _active[i];
            win.UpdateLayout();
            double h = win.ActualHeight > 0 ? win.ActualHeight : 66;
            double w = win.ActualWidth > 0 ? win.ActualWidth : 336;
            win.Left = rightDip - w - 14;
            win.Top = Math.Max(mon.WorkRect.Top / dpiY + 12, yCursor - h);
            yCursor = win.Top - 6;
        }
    }

    public void Dispose()
    {
        foreach (var t in _active.ToList())
            t.Close();
        _active.Clear();
    }
}
