using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace GammaDeck;

internal enum AutoSwitchKind
{
    None,
    Activate,
    RestorePrevious,
}

internal readonly record struct AutoSwitchDecision(AutoSwitchKind Kind, Profile? Profile = null);

/// <summary>
/// Matches the active foreground executable against profile ProcessName rules
/// and manages automatic activation / restoration without overriding manual hotkeys.
/// </summary>
internal sealed class AutoProfileTracker
{
    public Profile? AutoActiveProfile { get; private set; }
    private string _suppressedProcess = "";

    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string file = Path.GetFileName(name.Trim().Trim('"'));
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            file = file[..^4];
        return file.ToLowerInvariant();
    }

    public static bool MatchesProcess(string? pattern, string? processName)
    {
        string target = NormalizeProcessName(processName);
        if (target.Length == 0 || string.IsNullOrWhiteSpace(pattern)) return false;

        foreach (string token in pattern.Split(new[] { ',', ';' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (NormalizeProcessName(token) == target) return true;
        }
        return false;
    }

    public static Profile? FindMatchingProfile(IEnumerable<Profile> profiles, string? processName) =>
        profiles.FirstOrDefault(p => MatchesProcess(p.ProcessName, processName));

    /// <summary>
    /// Evaluates the current foreground process and returns whether a profile should be
    /// activated or the pre-auto state should be restored.
    /// </summary>
    public AutoSwitchDecision Evaluate(string? foregroundProcessName, IReadOnlyList<Profile> profiles, string selfProcessName = ForegroundProcess.SelfName)
    {
        string fg = NormalizeProcessName(foregroundProcessName);
        string self = NormalizeProcessName(selfProcessName);

        // Keep the current auto-profile active while the user inspects or tweaks GammaDeck itself.
        if (fg.Length > 0 && fg == self)
            return new AutoSwitchDecision(AutoSwitchKind.None);

        var match = FindMatchingProfile(profiles, fg);
        if (match != null)
        {
            if (_suppressedProcess == fg)
                return new AutoSwitchDecision(AutoSwitchKind.None);

            _suppressedProcess = "";
            if (ReferenceEquals(AutoActiveProfile, match))
                return new AutoSwitchDecision(AutoSwitchKind.None);

            AutoActiveProfile = match;
            return new AutoSwitchDecision(AutoSwitchKind.Activate, match);
        }

        _suppressedProcess = "";
        if (AutoActiveProfile != null)
        {
            AutoActiveProfile = null;
            return new AutoSwitchDecision(AutoSwitchKind.RestorePrevious);
        }

        return new AutoSwitchDecision(AutoSwitchKind.None);
    }

    /// <summary>
    /// Call when the user manually applies a profile, adjusts sliders, or resets.
    /// Suppresses auto-switching for the current foreground app until focus moves away.
    /// </summary>
    public void NotifyManualAction(string? foregroundProcessName, string selfProcessName = ForegroundProcess.SelfName)
    {
        AutoActiveProfile = null;
        string fg = NormalizeProcessName(foregroundProcessName);
        string self = NormalizeProcessName(selfProcessName);
        _suppressedProcess = fg.Length > 0 && fg != self ? fg : "";
    }

    public void Reset()
    {
        AutoActiveProfile = null;
        _suppressedProcess = "";
    }
}

/// <summary>
/// Reads the foreground window's executable name without opening a handle to that process
/// (anti-cheat friendly): the name comes from a Toolhelp process snapshot.
/// </summary>
internal static class ForegroundProcess
{
    internal const string SelfName = "GammaDeck";

    private static uint _cachedPid;
    private static string? _cachedName;

    public static string? GetActiveProcessName()
    {
        IntPtr hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;

        _ = Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return null;
        // The exe can have any name (e.g. "GammaDeck (1).exe"); the tracker knows this app as "GammaDeck".
        if (pid == (uint)Environment.ProcessId) return SelfName;

        // Only take a new snapshot when the foreground process changes.
        if (pid == _cachedPid && _cachedName != null) return _cachedName;

        string? name = FindExeName(pid);
        _cachedPid = pid;
        _cachedName = name;
        return name;
    }

    internal static string? FindExeName(uint pid) => ExeNames().GetValueOrDefault(pid);

    /// <summary>Executable name of every running process by id.</summary>
    internal static Dictionary<uint, string> ExeNames()
    {
        var names = new Dictionary<uint, string>();
        IntPtr snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snap == Native.INVALID_HANDLE_VALUE) return names;
        try
        {
            var entry = new Native.PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<Native.PROCESSENTRY32W>() };
            for (bool ok = Native.Process32FirstW(snap, ref entry); ok; ok = Native.Process32NextW(snap, ref entry))
                names[entry.th32ProcessID] = entry.szExeFile;
            return names;
        }
        finally
        {
            Native.CloseHandle(snap);
        }
    }
}
