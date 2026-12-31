using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace GammaDeck;

public sealed class Profile
{
    public string Name { get; set; } = "";
    public string Hotkey { get; set; } = "";
    /// <summary>GDI device name (e.g. \\.\DISPLAY1); empty = all monitors. Only used when <see cref="MonitorId"/> is empty.</summary>
    public string Monitor { get; set; } = "";
    /// <summary>Stable monitor device path; survives reboots and display renumbering (see <see cref="MonitorInfo.Resolve"/>).</summary>
    public string MonitorId { get; set; } = "";
    /// <summary>Optional foreground executable name(s), comma-separated (e.g. EscapeFromTarkov.exe).</summary>
    public string ProcessName { get; set; } = "";
    public ColorSettings Settings { get; set; } = new();
    /// <summary>Picture: empty = automatic, <see cref="CoverArt.BuiltIn"/>, or a file path.</summary>
    public string Cover { get; set; } = "";
    /// <summary>Horizontal center of the picture in a narrow strip (0..1); negative = automatic.</summary>
    public double CoverFocus { get; set; } = -1;

    public override string ToString() => Name;
}

/// <summary>Persisted as JSON in %AppData%\GammaDeck\config.json.</summary>
public sealed class AppConfig
{
    /// <summary>"en" or "tr"; empty = follow the system language.</summary>
    public string Language { get; set; } = "";
    public bool Reapply { get; set; } = true;
    public bool AutoProfile { get; set; } = true;
    public bool ApplyOnStartup { get; set; } = false;
    public string LastProfile { get; set; } = "";
    public string ResetHotkey { get; set; } = "Ctrl+Alt+0";
    /// <summary>Tray quick panel: screen dim 0..80 %.</summary>
    public double DimPercent { get; set; }
    /// <summary>Tray quick panel: warm "eye care" tint on top of the active profile.</summary>
    public bool EyeCare { get; set; }
    /// <summary>Image used by the preview; empty = built-in test pattern.</summary>
    public string PreviewImage { get; set; } = "";
    public List<Profile> Profiles { get; set; } = new();

    /// <summary>Install new versions by themselves while the PC is idle.</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <summary>Part of the editor's height the picture takes; set by dragging its lower edge.</summary>
    public double PictureShare { get; set; } = DefaultPictureShare;
    internal const double DefaultPictureShare = 0.32;
    /// <summary>Look up game artwork on Steam (sends the game or profile name to Steam's public search).</summary>
    public bool OnlineCovers { get; set; } = true;
    /// <summary>Pressing the active profile's hotkey again goes back to the profile before it.</summary>
    public bool HotkeyToggle { get; set; }

    internal static readonly string Dir = AppInstance.DataOverride ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GammaDeck");
    private static string DefaultFilePath => Path.Combine(Dir, "config.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AppConfig Load() => Load(DefaultFilePath);

    internal static AppConfig Load(string filePath)
    {
        if (!File.Exists(filePath)) return CreateDefault();
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(filePath), Options) ?? CreateDefault();
            foreach (var p in cfg.Profiles) p.Settings.MigrateUniformChannels();
            return cfg;
        }
        catch (Exception)
        {
            // Keep the unreadable file for the user instead of silently overwriting it.
            try
            {
                string dir = Path.GetDirectoryName(filePath) ?? Dir;
                File.Copy(filePath, Path.Combine(dir, "config.bad.json"), true);
            }
            catch (Exception) { /* backup is best effort */ }
            return CreateDefault();
        }
    }

    public bool Save() => Save(DefaultFilePath);

    /// <summary>
    /// Writes to a temp file and then swaps it in, so a power cut or crash mid-write never leaves
    /// a truncated config. Returns false (instead of throwing) when the file is locked or not writable.
    /// </summary>
    internal bool Save(string filePath)
    {
        string tmp = filePath + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, this, Options);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, filePath, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            try { File.Delete(tmp); } catch (Exception) { /* ignore */ }
            return false;
        }
    }

    private static AppConfig CreateDefault() => new()
    {
        Profiles =
        {
            new Profile { Name = "Desktop", Hotkey = "Ctrl+Alt+1" },
            new Profile { Name = "Tarkov Night", Hotkey = "Ctrl+Alt+2", Settings = new ColorSettings { Gamma = 1.6, Brightness = 5, Shadows = 30 } },
        },
    };
}
