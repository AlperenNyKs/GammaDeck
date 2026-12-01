using System;
using System.IO;
using Xunit;

namespace GammaDeck.Tests;

public sealed class AppConfigTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "GammaDeck.Tests." + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsAllProperties()
    {
        Directory.CreateDirectory(_tempDir);
        string path = Path.Combine(_tempDir, "config.json");

        var cfg = new AppConfig
        {
            Language = "tr",
            Reapply = false,
            AutoProfile = true,
            ApplyOnStartup = true,
            LastProfile = "Tarkov Night",
            ResetHotkey = "Ctrl+Shift+0",
            Profiles =
            {
                new Profile
                {
                    Name = "Tarkov Night",
                    Hotkey = "Ctrl+Alt+2",
                    Monitor = @"\\.\DISPLAY1",
                    ProcessName = "EscapeFromTarkov.exe",
                    Settings = ColorSettings.Uniform(1.75, 10, 5),
                },
            },
        };

        cfg.Save(path);
        var loaded = AppConfig.Load(path);

        Assert.Equal("tr", loaded.Language);
        Assert.False(loaded.Reapply);
        Assert.True(loaded.AutoProfile);
        Assert.True(loaded.ApplyOnStartup);
        Assert.Equal("Tarkov Night", loaded.LastProfile);
        Assert.Equal("Ctrl+Shift+0", loaded.ResetHotkey);
        Assert.Single(loaded.Profiles);
        Assert.Equal("EscapeFromTarkov.exe", loaded.Profiles[0].ProcessName);
        // v1.x uniform channel values are migrated into the global sliders on load.
        Assert.Equal(1.75, loaded.Profiles[0].Settings.Gamma);
        Assert.Equal(10, loaded.Profiles[0].Settings.Brightness);
        Assert.True(loaded.Profiles[0].Settings.Red.IsNeutral);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsNewColorSettings()
    {
        Directory.CreateDirectory(_tempDir);
        string path = Path.Combine(_tempDir, "config.json");
        var s = new ColorSettings
        {
            Shadows = 40, Temperature = 5000, Saturation = 130, ColorblindType = ColorblindType.Tritanopia,
            ColorblindStrength = 60, Sharpness = 70,
        };
        s.Curves.Master.Insert(1, new CurvePoint(0.25, 0.4));
        s.Red.Gamma = 1.2;
        var cfg = new AppConfig { DimPercent = 30, EyeCare = true, Profiles = { new Profile { Name = "X", Settings = s } } };

        cfg.Save(path);
        var loaded = AppConfig.Load(path).Profiles[0].Settings;

        Assert.Equal(40, loaded.Shadows);
        Assert.Equal(5000, loaded.Temperature);
        Assert.Equal(ColorblindType.Tritanopia, loaded.ColorblindType);
        Assert.Equal(70, loaded.Sharpness);
        Assert.Equal(3, loaded.Curves.Master.Count);
        Assert.Equal(1.2, loaded.Red.Gamma);
        Assert.Equal(30, AppConfig.Load(path).DimPercent);
    }

    [Fact]
    public void Load_CorruptJson_BacksUpBadFileAndReturnsDefaults()
    {
        Directory.CreateDirectory(_tempDir);
        string path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, "{ invalid json");

        var loaded = AppConfig.Load(path);

        Assert.True(File.Exists(Path.Combine(_tempDir, "config.bad.json")));
        Assert.Equal(2, loaded.Profiles.Count);
        Assert.Equal("Desktop", loaded.Profiles[0].Name);
    }

    [Fact]
    public void Save_ReplacesExistingFileAndLeavesNoTempFile()
    {
        Directory.CreateDirectory(_tempDir);
        string path = Path.Combine(_tempDir, "config.json");
        new AppConfig { LastProfile = "A" }.Save(path);

        Assert.True(new AppConfig { LastProfile = "B" }.Save(path));

        Assert.Equal("B", AppConfig.Load(path).LastProfile);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Save_LockedFile_ReturnsFalseAndKeepsOldContent()
    {
        Directory.CreateDirectory(_tempDir);
        string path = Path.Combine(_tempDir, "config.json");
        new AppConfig { LastProfile = "A" }.Save(path);

        bool ok;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            ok = new AppConfig { LastProfile = "B" }.Save(path);

        Assert.False(ok);
        Assert.Equal("A", AppConfig.Load(path).LastProfile);
        Assert.False(File.Exists(path + ".tmp"));
    }
}
