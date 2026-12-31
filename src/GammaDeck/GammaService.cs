using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace GammaDeck;

/// <param name="DeviceName">GDI name (\\.\DISPLAYn); can change between sessions.</param>
/// <param name="Id">Stable monitor device path; empty when Windows does not report one.</param>
/// <param name="SupportsRamp">False for displays without a readable gamma ramp (virtual / indirect / remote displays).</param>
public sealed record MonitorInfo(string DeviceName, string Label, string Id = "", bool SupportsRamp = true)
{
    public override string ToString() => Label;

    /// <summary>
    /// Finds the GDI device for a saved profile monitor: by stable id first, then (for profiles saved
    /// before ids existed) by GDI name. Returns "" (= all monitors) when the monitor is not connected.
    /// </summary>
    public static string Resolve(string monitorId, string legacyDevice, IReadOnlyList<MonitorInfo> monitors)
    {
        if (!string.IsNullOrEmpty(monitorId))
        {
            foreach (var m in monitors)
                if (string.Equals(m.Id, monitorId, StringComparison.OrdinalIgnoreCase)) return m.DeviceName;
            return "";
        }
        foreach (var m in monitors)
            if (m.DeviceName == legacyDevice) return m.DeviceName;
        return "";
    }
}

/// <summary>
/// Reads and writes the GPU output gamma ramp per display via GDI.
/// The ramps found at startup are kept so they can be restored on exit or crash. They are also written to
/// disk while a changed ramp is on screen: if the process is killed, the next start still knows the originals
/// instead of taking the leftover ramp for one.
/// </summary>
public sealed class GammaService
{
    private readonly Dictionary<string, ushort[]> _original = new();
    private readonly string _statePath;
    private Dictionary<string, ushort[]> _leftover;
    private readonly HashSet<string> _touched = new();
    private bool _stateSaved;
    private bool _closed;

    public IReadOnlyList<MonitorInfo> Monitors { get; private set; } = Array.Empty<MonitorInfo>();

    public GammaService() : this(Path.Combine(AppConfig.Dir, "original-ramps.json")) { }

    internal GammaService(string statePath)
    {
        _statePath = statePath;
        _leftover = LoadState(statePath);
        RefreshMonitors();
    }

    /// <summary>
    /// Re-enumerates attached displays and captures the startup ramp of any newly connected monitor.
    /// Existing original ramps are preserved so already-modified displays keep their true baseline.
    /// </summary>
    public void RefreshMonitors()
    {
        var list = EnumerateMonitors();
        foreach (var m in list)
        {
            if (_original.ContainsKey(m.DeviceName)) continue;
            var ramp = GetRamp(m.DeviceName);
            if (ramp == null) continue;
            if (_leftover.TryGetValue(StateKey(m), out var saved))
            {
                ramp = saved;
                _touched.Add(m.DeviceName);
            }
            _original[m.DeviceName] = ramp;
            _stateSaved = false;
        }
        Monitors = list.Select(m => m with { SupportsRamp = _original.ContainsKey(m.DeviceName) }).ToList();
    }

    public bool SetRamp(string device, ushort[] ramp)
    {
        if (_closed) return false;
        if (!_stateSaved) SaveState();
        _touched.Add(device);
        return Write(device, ramp);
    }

    private static string StateKey(MonitorInfo m) => m.Id.Length > 0 ? m.Id : m.DeviceName;

    private void SaveState()
    {
        _stateSaved = true; // one attempt is enough: this only matters after a kill
        try
        {
            var state = new Dictionary<string, ushort[]>(_leftover);
            foreach (var m in Monitors)
                if (_original.TryGetValue(m.DeviceName, out var ramp)) state[StateKey(m)] = ramp;
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllText(_statePath, JsonSerializer.Serialize(state));
            _leftover = state;
        }
        catch (Exception) { /* best effort */ }
    }

    internal static Dictionary<string, ushort[]> LoadState(string path)
    {
        try
        {
            if (!File.Exists(path)) return new();
            var state = JsonSerializer.Deserialize<Dictionary<string, ushort[]>>(File.ReadAllText(path)) ?? new();
            return state.Where(e => e.Value is { Length: 768 }).ToDictionary(e => e.Key, e => e.Value);
        }
        catch (Exception) { return new(); }
    }

    /// <summary>
    /// Compares the display's current GPU gamma ramp against <paramref name="expectedRamp"/> using
    /// <paramref name="readBuffer"/> (zero allocation) and re-applies only if it drifted.
    /// Sets <paramref name="overwritten"/> to true when an external ramp change was detected.
    /// </summary>
    public bool SetRampIfChanged(string device, ushort[] expectedRamp, ushort[] readBuffer, out bool overwritten)
    {
        overwritten = false;
        if (_closed) return false;

        if (TryGetRamp(device, readBuffer))
        {
            if (RampsEqual(readBuffer, expectedRamp)) return true;
            // A ramp Windows rejects never matches either; that is not another program overwriting it.
            return overwritten = Write(device, expectedRamp);
        }
        return Write(device, expectedRamp);
    }

    internal static bool RampsEqual(ReadOnlySpan<ushort> a, ReadOnlySpan<ushort> b) =>
        a.Length == b.Length && a.SequenceEqual(b);

    /// <summary>Restores the ramps captured at startup on all displays.</summary>
    public void RestoreOriginal()
    {
        foreach (var (device, ramp) in _original) Write(device, ramp);
    }

    /// <summary>Restores the ramps captured at startup for the specified displays.</summary>
    public void RestoreOriginal(IEnumerable<string> devices)
    {
        foreach (var device in devices)
        {
            if (_original.TryGetValue(device, out var ramp)) Write(device, ramp);
        }
    }

    /// <summary>Restores the original ramps and blocks any further changes (used on exit/crash).</summary>
    public void RestoreAndClose()
    {
        if (_closed) return;
        _closed = true;
        RestoreOriginal(_touched); // displays that were never changed may have been calibrated by another tool since
        try { File.Delete(_statePath); }
        catch (Exception) { /* best effort */ }
    }

    private static bool Write(string device, ushort[] ramp)
    {
        IntPtr hdc = Native.CreateDC(null, device, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero) return false;
        try { return Native.SetDeviceGammaRamp(hdc, ramp); }
        finally { Native.DeleteDC(hdc); }
    }

    private static ushort[]? GetRamp(string device)
    {
        var ramp = new ushort[768];
        return TryGetRamp(device, ramp) ? ramp : null;
    }

    private static bool TryGetRamp(string device, ushort[] buffer)
    {
        IntPtr hdc = Native.CreateDC(null, device, null, IntPtr.Zero);
        if (hdc == IntPtr.Zero) return false;
        try { return Native.GetDeviceGammaRamp(hdc, buffer); }
        finally { Native.DeleteDC(hdc); }
    }

    private static List<MonitorInfo> EnumerateMonitors()
    {
        var list = new List<MonitorInfo>();
        Dictionary<string, (string Id, string Name)> targets;
        try { targets = DisplayConfig.MonitorsByGdiName(); }
        catch (Exception) { targets = new(); }

        var adapter = new Native.DISPLAY_DEVICE { cb = Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
        for (uint i = 0; Native.EnumDisplayDevices(null, i, ref adapter, 0); i++)
        {
            if ((adapter.StateFlags & Native.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;

            targets.TryGetValue(adapter.DeviceName, out var target);
            string friendly = target.Name ?? "";
            if (friendly.Length == 0)
            {
                // No EDID name (e.g. some laptop panels): fall back to the driver's monitor/adapter string.
                var monitor = new Native.DISPLAY_DEVICE { cb = Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
                friendly = Native.EnumDisplayDevices(adapter.DeviceName, 0, ref monitor, 0)
                    ? monitor.DeviceString
                    : adapter.DeviceString;
            }
            string number = adapter.DeviceName.Replace(@"\\.\DISPLAY", "");
            string primary = (adapter.StateFlags & Native.DISPLAY_DEVICE_PRIMARY_DEVICE) != 0 ? "  ★" : "";
            list.Add(new MonitorInfo(adapter.DeviceName, $"{number}: {friendly}{primary}", target.Id ?? ""));
        }
        return list;
    }
}

/// <summary>
/// Tiny, size-capped log of external gamma ramp overwrites detected during re-apply.
/// Capped at 50 lines (~4 KB max) so it never bloats disk or memory.
/// </summary>
internal static class OverrideLog
{
    internal const int MaxLines = 50;
    private const int TrimThreshold = 80;
    private static string DefaultPath => Path.Combine(AppConfig.Dir, "overrides.log");

    public static void Record(string device, string? foregroundProcess) =>
        Record(DefaultPath, device, foregroundProcess, DateTime.Now);

    internal static void Record(string filePath, string device, string? foregroundProcess, DateTime timestamp)
    {
        try
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string proc = string.IsNullOrWhiteSpace(foregroundProcess) ? "(none)" : foregroundProcess;
            string line = $"{timestamp:yyyy-MM-dd HH:mm:ss} | {device} | {proc}";
            File.AppendAllLines(filePath, new[] { line });

            var lines = File.ReadAllLines(filePath);
            if (lines.Length > TrimThreshold)
                File.WriteAllLines(filePath, lines[^MaxLines..]);
        }
        catch (Exception) { /* best effort diagnostic log */ }
    }
}
