using System.Runtime.InteropServices;
using ShotSense.Core.Native;

namespace ShotSense.Core.Capture;

/// <summary>
/// Reliable Win32 GDI BitBlt screen and window capturer.
/// Used both as a fallback when DXGI Desktop Duplication is unavailable (e.g., RDP/Session 0/protected states)
/// and for fast multi-monitor virtual-screen snapshots.
/// </summary>
public static unsafe class GdiScreenCapturer
{
    public static CaptureFrame CaptureVirtualScreen(bool includeCursor = false)
    {
        var bounds = Win32Native.GetVirtualScreenBounds();
        return CaptureRegion(bounds.Left, bounds.Top, bounds.Width, bounds.Height, includeCursor);
    }

    public static CaptureFrame CaptureRegion(int x, int y, int width, int height, bool includeCursor = false)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Capture dimensions must be positive.");

        nint screenDc = Win32Native.GetDC(0);
        if (screenDc == 0)
            throw new InvalidOperationException("Failed to acquire desktop device context.");

        nint memDc = 0;
        nint dib = 0;
        nint oldObj = 0;
        try
        {
            memDc = Win32Native.CreateCompatibleDC(screenDc);
            if (memDc == 0)
                throw new InvalidOperationException("CreateCompatibleDC failed.");

            var bmi = new Win32Native.BITMAPINFO
            {
                bmiHeader = new Win32Native.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Win32Native.BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // negative => top-down DIB matching CaptureFrame
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = Win32Native.BI_RGB
                }
            };

            dib = Win32Native.CreateDIBSection(memDc, ref bmi, Win32Native.DIB_RGB_COLORS, out nint bits, 0, 0);
            if (dib == 0 || bits == 0)
                throw new InvalidOperationException("CreateDIBSection failed.");

            oldObj = Win32Native.SelectObject(memDc, dib);
            bool usedCaptureBlt = Win32Native.BitBlt(memDc, 0, 0, width, height, screenDc, x, y, Win32Native.SRCCOPY | Win32Native.CAPTUREBLT);
            if (!usedCaptureBlt)
            {
                // Fallback without CAPTUREBLT in case restricted session rejects layered-window flag
                if (!Win32Native.BitBlt(memDc, 0, 0, width, height, screenDc, x, y, Win32Native.SRCCOPY))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "BitBlt failed.");
            }

            if (includeCursor)
                DrawCursorOntoDc(memDc, x, y);

            Win32Native.GdiFlush();

            var frame = new CaptureFrame(width, height);
            Marshal.Copy(bits, frame.Pixels, 0, frame.Pixels.Length);
            frame.EnsureOpaqueAlpha();

            // Guard against rare compositor/layered-window blackouts under CAPTUREBLT by retrying plain SRCCOPY.
            if (usedCaptureBlt && frame.IsAllBlack() &&
                Win32Native.BitBlt(memDc, 0, 0, width, height, screenDc, x, y, Win32Native.SRCCOPY))
            {
                if (includeCursor)
                    DrawCursorOntoDc(memDc, x, y);
                Win32Native.GdiFlush();
                var retry = new CaptureFrame(width, height);
                Marshal.Copy(bits, retry.Pixels, 0, retry.Pixels.Length);
                retry.EnsureOpaqueAlpha();
                if (!retry.IsAllBlack())
                    return retry;
            }

            return frame;
        }
        finally
        {
            if (oldObj != 0 && memDc != 0) Win32Native.SelectObject(memDc, oldObj);
            if (dib != 0) Win32Native.DeleteObject(dib);
            if (memDc != 0) Win32Native.DeleteDC(memDc);
            Win32Native.ReleaseDC(0, screenDc);
        }
    }

    public static void DrawCursorOntoDc(nint memDc, int originX, int originY)
    {
        var ci = new Win32Native.CURSORINFO { cbSize = Marshal.SizeOf<Win32Native.CURSORINFO>() };
        if (!Win32Native.GetCursorInfo(ref ci) || ci.flags != Win32Native.CURSOR_SHOWING || ci.hCursor == 0)
            return;

        if (!Win32Native.GetIconInfo(ci.hCursor, out var iconInfo))
            return;

        try
        {
            int drawX = ci.ptScreenPos.X - iconInfo.xHotspot - originX;
            int drawY = ci.ptScreenPos.Y - iconInfo.yHotspot - originY;
            Win32Native.DrawIconEx(memDc, drawX, drawY, ci.hCursor, 0, 0, 0, 0, Win32Native.DI_NORMAL);
        }
        finally
        {
            if (iconInfo.hbmMask != 0) Win32Native.DeleteObject(iconInfo.hbmMask);
            if (iconInfo.hbmColor != 0) Win32Native.DeleteObject(iconInfo.hbmColor);
        }
    }
}
