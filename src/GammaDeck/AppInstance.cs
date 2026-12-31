using System;

namespace GammaDeck;

/// <summary>
/// Names shared between processes. Setting GAMMADECK_DATA to a folder runs a separate instance that keeps
/// its config there and never touches autostart, so a build can be tried next to the installed app.
/// </summary>
internal static class AppInstance
{
    public static readonly string? DataOverride = Environment.GetEnvironmentVariable("GAMMADECK_DATA") is { Length: > 0 } dir ? dir : null;

    public static bool IsSandbox => DataOverride != null;

    // The installer waits on the "SingleInstance" name; keep it in sync with installer/GammaDeck.iss.
    public static string KernelName(string name) => @"Local\GammaDeck." + name + (IsSandbox ? ".Sandbox" : "");
}
