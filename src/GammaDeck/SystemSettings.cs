using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GammaDeck;

/// <summary>HKLM GdiIcmGammaRange: without it Windows rejects strong gamma ramps.</summary>
internal static class GammaRange
{
    private const string KeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ICM";
    private const string ValueName = "GdiIcmGammaRange";
    public const string HelperArg = "--set-gamma-range";

    public static bool IsUnlocked()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath);
            return key?.GetValue(ValueName) is int v && v == 256;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Runs inside the elevated helper process.</summary>
    public static bool WriteValue()
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(KeyPath);
            key.SetValue(ValueName, 256, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Starts this exe elevated (UAC prompt) to write the value. Returns true on success.</summary>
    public static bool RequestUnlock()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, HelperArg)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            if (p == null) return false;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Win32Exception) { return false; } // UAC cancelled
    }
}

/// <summary>HKCU Run key entry for "start with Windows".</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "GammaDeck";
    public const string MinimizedArg = "--minimized";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(Name) != null;
        }
        catch (Exception) { return false; }
    }

    private static string Command => $"\"{Environment.ProcessPath}\" {MinimizedArg}";

    /// <summary>Returns false when the registry write is blocked (e.g. by policy).</summary>
    public static bool Set(bool enabled)
    {
        if (AppInstance.IsSandbox) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (enabled) key.SetValue(Name, Command);
            else key.DeleteValue(Name, false);
            return true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>If autostart is on but points at an old exe location (app was moved), points it at this exe.</summary>
    public static void RefreshPath()
    {
        if (AppInstance.IsSandbox) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            if (key?.GetValue(Name) is string value && !string.Equals(value, Command, StringComparison.OrdinalIgnoreCase))
                Set(true);
        }
        catch (Exception) { /* leave it as it is */ }
    }
}

/// <summary>Tells whether the user is away, so an update restart (colors reset for a moment) disturbs nobody.</summary>
internal static class UserActivity
{
    private static readonly TimeSpan IdleTime = TimeSpan.FromMinutes(5);

    public static bool IsFullScreen() =>
        Native.SHQueryUserNotificationState(out int state) != 0 ||
        state is Native.QUNS_BUSY or Native.QUNS_RUNNING_D3D_FULL_SCREEN or Native.QUNS_PRESENTATION_MODE;

    public static bool IsAway()
    {
        // Games and videos: input can be idle (gamepad, cutscene) while the screen is in use.
        if (IsFullScreen()) return false;

        var info = new Native.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<Native.LASTINPUTINFO>() };
        return Native.GetLastInputInfo(ref info) &&
               unchecked((uint)Environment.TickCount - info.dwTime) >= IdleTime.TotalMilliseconds;
    }
}

/// <summary>Active display paths from the Windows display configuration (CCD) API.</summary>
internal static class DisplayConfig
{
    public static Native.PATH_INFO[] ActivePaths()
    {
        if (Native.GetDisplayConfigBufferSizes(Native.QDC_ONLY_ACTIVE_PATHS, out uint numPaths, out uint numModes) != 0)
            return Array.Empty<Native.PATH_INFO>();
        var paths = new Native.PATH_INFO[numPaths];
        var modes = new Native.MODE_INFO[numModes];
        if (Native.QueryDisplayConfig(Native.QDC_ONLY_ACTIVE_PATHS, ref numPaths, paths, ref numModes, modes, IntPtr.Zero) != 0)
            return Array.Empty<Native.PATH_INFO>();
        return paths[..(int)numPaths];
    }

    /// <summary>GDI device name (\\.\DISPLAYn) of a path's source, or null.</summary>
    public static string? GdiName(Native.PATH_INFO path)
    {
        var name = new Native.SOURCE_DEVICE_NAME();
        name.header.type = Native.DEVICE_INFO_GET_SOURCE_NAME;
        name.header.size = (uint)Marshal.SizeOf<Native.SOURCE_DEVICE_NAME>();
        name.header.adapterId = path.sourceInfo.adapterId;
        name.header.id = path.sourceInfo.id;
        return Native.DisplayConfigGetDeviceInfo(ref name) == 0 ? name.viewGdiDeviceName : null;
    }

    /// <summary>
    /// Per GDI device name: the monitor's device path (stable across reboots and display renumbering,
    /// unlike \\.\DISPLAYn) and its EDID model name.
    /// </summary>
    public static Dictionary<string, (string Id, string Name)> MonitorsByGdiName()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in ActivePaths())
        {
            string? gdi = GdiName(path);
            if (gdi == null || result.ContainsKey(gdi)) continue; // cloned displays: keep the first

            var target = new Native.TARGET_DEVICE_NAME();
            target.header.type = Native.DEVICE_INFO_GET_TARGET_NAME;
            target.header.size = (uint)Marshal.SizeOf<Native.TARGET_DEVICE_NAME>();
            target.header.adapterId = path.targetInfo.adapterId;
            target.header.id = path.targetInfo.id;
            if (Native.DisplayConfigGetDeviceInfo(ref target) == 0)
                result[gdi] = (target.monitorDevicePath ?? "", target.monitorFriendlyDeviceName ?? "");
        }
        return result;
    }
}

/// <summary>Detects displays running in HDR mode (gamma ramps do not apply there).</summary>
internal static class Hdr
{
    public static List<string> EnabledDisplays()
    {
        var result = new List<string>();
        foreach (var path in DisplayConfig.ActivePaths())
        {
            if (!IsHdr(path.targetInfo)) continue;
            result.Add(DisplayConfig.GdiName(path) ?? "?");
        }
        return result;
    }

    private static bool IsHdr(Native.PATH_TARGET_INFO target)
    {
        // Windows 11 24H2+: activeColorMode tells HDR apart from SDR "auto color management".
        var info2 = new Native.ADVANCED_COLOR_INFO_2();
        info2.header.type = Native.DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2;
        info2.header.size = (uint)Marshal.SizeOf<Native.ADVANCED_COLOR_INFO_2>();
        info2.header.adapterId = target.adapterId;
        info2.header.id = target.id;
        if (Native.DisplayConfigGetDeviceInfo(ref info2) == 0) return info2.activeColorMode == 2;

        // Older builds: advancedColorEnabled bit.
        var info = new Native.ADVANCED_COLOR_INFO();
        info.header.type = Native.DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
        info.header.size = (uint)Marshal.SizeOf<Native.ADVANCED_COLOR_INFO>();
        info.header.adapterId = target.adapterId;
        info.header.id = target.id;
        return Native.DisplayConfigGetDeviceInfo(ref info) == 0 && (info.value & 0x2) != 0;
    }
}
