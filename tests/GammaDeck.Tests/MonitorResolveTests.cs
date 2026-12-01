using System;
using System.IO;
using Xunit;

namespace GammaDeck.Tests;

public sealed class MonitorResolveTests
{
    private const string Dell = @"\\?\DISPLAY#DELA1B2#5&1a2b3c&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
    private const string Lg = @"\\?\DISPLAY#GSM5B7F#5&1a2b3c&0&UID4353#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

    [Fact]
    public void ById_FindsMonitorEvenAfterRenumbering()
    {
        // Saved when the LG was DISPLAY2; after a reboot Windows numbers it DISPLAY1.
        var monitors = new[] { new MonitorInfo(@"\\.\DISPLAY1", "1: LG", Lg), new MonitorInfo(@"\\.\DISPLAY2", "2: Dell", Dell) };
        Assert.Equal(@"\\.\DISPLAY1", MonitorInfo.Resolve(Lg, @"\\.\DISPLAY2", monitors));
    }

    [Fact]
    public void ById_MonitorNotConnected_FallsBackToAllMonitors()
    {
        var monitors = new[] { new MonitorInfo(@"\\.\DISPLAY2", "2: Dell", Dell) };
        Assert.Equal("", MonitorInfo.Resolve(Lg, @"\\.\DISPLAY2", monitors));
    }

    [Fact]
    public void LegacyProfileWithoutId_UsesGdiName()
    {
        var monitors = new[] { new MonitorInfo(@"\\.\DISPLAY1", "1: LG", Lg), new MonitorInfo(@"\\.\DISPLAY2", "2: Dell", Dell) };
        Assert.Equal(@"\\.\DISPLAY2", MonitorInfo.Resolve("", @"\\.\DISPLAY2", monitors));
        Assert.Equal("", MonitorInfo.Resolve("", @"\\.\DISPLAY5", monitors));
        Assert.Equal("", MonitorInfo.Resolve("", "", monitors));
    }

    [Fact]
    public void LegacyConfigWithoutMonitorId_LoadsWithEmptyId()
    {
        string dir = Path.Combine(Path.GetTempPath(), "GammaDeck.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """{ "Profiles": [ { "Name": "Old", "Monitor": "\\\\.\\DISPLAY2" } ] }""");

            var p = AppConfig.Load(path).Profiles[0];

            Assert.Equal(@"\\.\DISPLAY2", p.Monitor);
            Assert.Equal("", p.MonitorId);
        }
        finally { Directory.Delete(dir, true); }
    }
}
