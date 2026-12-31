using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GammaDeck;

/// <param name="FullScreen">Borderless window over its whole monitor: most likely a game.</param>
internal sealed record RunningApp(string ExeName, string Title, bool FullScreen);

/// <summary>
/// Programs with a window on the taskbar, for picking a profile's app without looking for its file.
/// Like <see cref="ForegroundProcess"/> it never opens a handle to another process (anti-cheat friendly):
/// titles come from the window list and names from a Toolhelp snapshot.
/// </summary>
internal static class RunningApps
{
    // Shell windows that are always there and never a game.
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "ApplicationFrameHost.exe", "TextInputHost.exe", "SystemSettings.exe",
        "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe",
    };

    /// <summary>Full-screen programs first, then most recently used first.</summary>
    public static List<RunningApp> List()
    {
        var windows = new List<(uint Pid, string Title, bool FullScreen)>();
        Native.EnumWindows((hwnd, lParam) =>
        {
            if (!IsTaskbarWindow(hwnd)) return true;
            _ = Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId) return true;

            var title = new StringBuilder(256);
            if (Native.GetWindowText(hwnd, title, title.Capacity) > 0)
                windows.Add((pid, title.ToString(), IsFullScreen(hwnd)));
            return true;
        }, IntPtr.Zero);

        var names = ForegroundProcess.ExeNames();
        return windows
            .Where(w => names.ContainsKey(w.Pid) && !Ignored.Contains(names[w.Pid]))
            .Select(w => new RunningApp(names[w.Pid], w.Title, w.FullScreen))
            .OrderByDescending(a => a.FullScreen) // stable: keeps the window order otherwise
            .DistinctBy(a => a.ExeName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsTaskbarWindow(IntPtr hwnd)
    {
        if (!Native.IsWindowVisible(hwnd) || Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return false;
        if ((Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) & Native.WS_EX_TOOLWINDOW) != 0) return false;
        // Suspended store apps and windows on other virtual desktops stay "visible" but are cloaked.
        return Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) != 0 || cloaked == 0;
    }

    private static bool IsFullScreen(IntPtr hwnd)
    {
        if ((Native.GetWindowLong(hwnd, Native.GWL_STYLE) & Native.WS_CAPTION) == Native.WS_CAPTION) return false;
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetWindowRect(hwnd, out var r) ||
            !Native.GetMonitorInfo(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST), ref info)) return false;
        var m = info.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    /// <summary>Adds an exe to a comma-separated rule, or removes it when it is already there.</summary>
    internal static string Toggle(string rule, string exeName)
    {
        var names = rule.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (names.RemoveAll(n => AutoProfileTracker.MatchesProcess(n, exeName)) == 0) names.Add(exeName);
        return string.Join(", ", names);
    }
}
