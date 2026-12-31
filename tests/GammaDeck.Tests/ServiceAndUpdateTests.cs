using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace GammaDeck.Tests;

public sealed class ServiceAndUpdateTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "GammaDeck.Tests." + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void RampsEqual_DetectsIdenticalAndModifiedRamps()
    {
        var a = ColorSettings.Uniform(1.5, 5, 0).BuildRamp();
        var b = ColorSettings.Uniform(1.5, 5, 0).BuildRamp();

        Assert.True(GammaService.RampsEqual(a, b));

        b[300] ^= 1;
        Assert.False(GammaService.RampsEqual(a, b));
        Assert.False(GammaService.RampsEqual(a, new ushort[10]));
    }

    [Fact]
    public void OverrideLog_CapsFileSizeAtMaxLines()
    {
        string logPath = Path.Combine(_tempDir, "overrides.log");
        var now = new DateTime(2026, 12, 1, 11, 30, 0);

        for (int i = 0; i < 81; i++)
            OverrideLog.Record(logPath, @"\\.\DISPLAY1", $"app{i}.exe", now.AddSeconds(i));

        Assert.Equal(OverrideLog.MaxLines, File.ReadAllLines(logPath).Length);

        for (int i = 81; i < 95; i++)
            OverrideLog.Record(logPath, @"\\.\DISPLAY1", $"app{i}.exe", now.AddSeconds(i));

        var lines = File.ReadAllLines(logPath);
        Assert.InRange(lines.Length, OverrideLog.MaxLines, 80);
        Assert.Contains("app94.exe", lines[^1]);
        Assert.DoesNotContain("app0.exe", lines[0]);
    }

    [Theory]
    [InlineData("v1.2.3", 1, 2, 3, 0)]
    [InlineData("V2.0", 2, 0, 0, 0)]
    [InlineData("1.0.5-rc1", 1, 0, 5, 0)]
    public void TryParseVersion_ParsesTags(string tag, int maj, int min, int build, int rev)
    {
        Assert.True(UpdateChecker.TryParseVersion(tag, out var parsed));
        Assert.Equal(new Version(maj, min, build, rev), parsed);
    }

    [Fact]
    public void ParseLatestRelease_ReturnsUpdateOnlyWhenNewer()
    {
        var current = new Version(1, 0, 0, 0);

        string newerJson = """
            {
              "tag_name": "v1.1.0",
              "html_url": "https://github.com/AlperenNyKs/GammaDeck/releases/tag/v1.1.0"
            }
            """;
        var update = UpdateChecker.ParseLatestRelease(newerJson, current);
        Assert.NotNull(update);
        Assert.Equal("v1.1.0", update!.Tag);
        Assert.Equal("https://github.com/AlperenNyKs/GammaDeck/releases/tag/v1.1.0", update.Url);

        string sameJson = """{ "tag_name": "v1.0.0", "html_url": "https://github.com/AlperenNyKs/GammaDeck/releases/tag/v1.0.0" }""";
        Assert.Null(UpdateChecker.ParseLatestRelease(sameJson, current));

        string olderJson = """{ "tag_name": "v0.9.5" }""";
        Assert.Null(UpdateChecker.ParseLatestRelease(olderJson, current));
    }

    [Fact]
    public void ParseLatestRelease_FallsBackOnUntrustedUrl()
    {
        string json = """
            {
              "tag_name": "v1.2.0",
              "html_url": "https://evil.example.com/fake"
            }
            """;
        var update = UpdateChecker.ParseLatestRelease(json, new Version(1, 0, 0, 0));
        Assert.NotNull(update);
        Assert.Equal(UpdateChecker.ReleasesPageUrl, update!.Url);
    }

    private const string Sha = "2358016819d3c8d05427618de8fd54e86b58fd1d71ec785de93d91e21e2d00e0";

    private static UpdateInfo? ParseWithAsset(string name, string url, string digest) =>
        UpdateChecker.ParseLatestRelease($$"""
            {
              "tag_name": "v1.6.0",
              "assets": [
                { "name": "notes.txt", "browser_download_url": "https://github.com/AlperenNyKs/GammaDeck/releases/download/v1.6.0/notes.txt" },
                { "name": "{{name}}", "browser_download_url": "{{url}}", "digest": "{{digest}}", "size": 42 }
              ]
            }
            """, new Version(1, 5, 0));

    private const string SetupName = "GammaDeck-Setup-1.6.0.exe";
    private const string SetupUrl = "https://github.com/AlperenNyKs/GammaDeck/releases/download/v1.6.0/" + SetupName;

    [Fact]
    public void ParseLatestRelease_FindsVerifiedSetup()
    {
        var setup = ParseWithAsset(SetupName, SetupUrl, "sha256:" + Sha)!.Setup;
        Assert.NotNull(setup);
        Assert.Equal(SetupName, setup!.Name);
        Assert.Equal(Sha, setup.Sha256);
        Assert.Equal(42, setup.Size);
    }

    [Theory]
    [InlineData(SetupName, "https://evil.example.com/AlperenNyKs/GammaDeck/releases/download/v1.6.0/x.exe", "sha256:" + Sha)]
    [InlineData(SetupName, "http://github.com/AlperenNyKs/GammaDeck/releases/download/v1.6.0/x.exe", "sha256:" + Sha)]
    [InlineData(SetupName, "https://github.com/someone/GammaDeck/releases/download/v1.6.0/x.exe", "sha256:" + Sha)]
    [InlineData(SetupName, SetupUrl, "")]
    [InlineData(SetupName, SetupUrl, "sha256:abc")]
    [InlineData("GammaDeck.exe", SetupUrl, "sha256:" + Sha)]
    [InlineData("GammaDeck-Setup-/../x.exe", SetupUrl, "sha256:" + Sha)]
    public void ParseLatestRelease_OffersOnlyThePageWithoutTrustedSetup(string name, string url, string digest)
    {
        var update = ParseWithAsset(name, url, digest);
        Assert.NotNull(update);
        Assert.Null(update!.Setup);
    }

    [Fact]
    public async Task OpenVerifiedAsync_ChecksHashAndLocksFile()
    {
        Directory.CreateDirectory(_tempDir);
        string path = Path.Combine(_tempDir, "setup.exe");
        File.WriteAllText(path, "installer");
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateChecker.OpenVerifiedAsync(path, Sha));
        using (await UpdateChecker.OpenVerifiedAsync(path, sha.ToLowerInvariant()))
            Assert.Throws<IOException>(() => File.WriteAllText(path, "changed"));
    }

    [Fact]
    public void LoadState_KeepsOnlyCompleteRamps()
    {
        Directory.CreateDirectory(_tempDir);
        string path = Path.Combine(_tempDir, "original-ramps.json");
        Assert.Empty(GammaService.LoadState(path));

        var ramp = new ColorSettings().BuildRamp();
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(
            new System.Collections.Generic.Dictionary<string, ushort[]> { ["good"] = ramp, ["short"] = new ushort[10] }));
        var state = GammaService.LoadState(path);
        Assert.Equal(ramp, Assert.Single(state).Value);

        File.WriteAllText(path, "{ broken");
        Assert.Empty(GammaService.LoadState(path));
    }

    [Fact]
    public void OutputPercent_ReportsNeutralAndLiftedLevels()
    {
        Assert.Equal(50, LutView.OutputPercent(new ColorSettings().BuildRamp(), 128), 0);
        Assert.True(LutView.OutputPercent(new ColorSettings { Gamma = 1.6 }.BuildRamp(), 13) > 12);
    }
}
