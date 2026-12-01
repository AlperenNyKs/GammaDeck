using System;
using System.Windows;

namespace GammaDeck;

/// <summary>
/// Screen geometry helpers so window size and tray panel position follow the user's monitor,
/// scale factor and taskbar edge instead of assuming one particular setup.
/// </summary>
internal static class ScreenPlacement
{
    /// <summary>Monitor under the mouse cursor: full bounds and work area in physical pixels, plus its DPI.</summary>
    public static (Int32Rect Bounds, Int32Rect Work, double Dpi, Point Cursor) MonitorAtCursor()
    {
        Native.GetCursorPos(out var pt);
        IntPtr hmon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(hmon, ref info);
        double dpi = Native.GetDpiForMonitor(hmon, 0 /* MDT_EFFECTIVE_DPI */, out uint dx, out _) == 0 && dx > 0 ? dx : 96;
        return (ToRect(info.rcMonitor), ToRect(info.rcWork), dpi, new Point(pt.X, pt.Y));
    }

    private static Int32Rect ToRect(Native.RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    /// <summary>
    /// Top-left position (physical pixels) for a panel of <paramref name="size"/> next to the taskbar.
    /// The taskbar edge is where the work area is shorter than the monitor; with no visible taskbar
    /// on that monitor (auto-hide) the bottom edge is used. The panel follows the cursor along the
    /// taskbar and always stays inside the work area.
    /// </summary>
    public static Point TrayPanelPosition(Int32Rect monitor, Int32Rect work, Point cursor, Size size, double margin)
    {
        double wl = work.X, wt = work.Y, wr = work.X + work.Width, wb = work.Y + work.Height;
        double x = Math.Clamp(cursor.X - size.Width / 2, wl + margin, Math.Max(wl + margin, wr - size.Width - margin));
        double y = Math.Clamp(cursor.Y - size.Height / 2, wt + margin, Math.Max(wt + margin, wb - size.Height - margin));

        if (wt > monitor.Y) y = wt + margin;                                  // taskbar on top
        else if (wl > monitor.X) x = wl + margin;                             // taskbar on the left
        else if (wr < monitor.X + monitor.Width) x = wr - size.Width - margin; // taskbar on the right
        else y = wb - size.Height - margin;                                   // bottom (or hidden)

        return new Point(Math.Round(x), Math.Round(y));
    }
}
