using System.Linq;
using System.Collections.Generic;
using Xunit;

namespace GammaDeck.Tests;

public sealed class AppMatcherTests
{
    [Theory]
    [InlineData("EscapeFromTarkov.exe", "escapefromtarkov")]
    [InlineData("escapefromtarkov", "escapefromtarkov")]
    [InlineData(@"C:\Games\EFT\EscapeFromTarkov.exe", "escapefromtarkov")]
    [InlineData("  \"cs2.exe\" ", "cs2")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public void NormalizeProcessName_HandlesPathsExtensionsAndWhitespace(string? input, string expected)
    {
        Assert.Equal(expected, AutoProfileTracker.NormalizeProcessName(input));
    }

    [Fact]
    public void FindExeName_ResolvesOwnProcessFromSnapshot()
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        string? name = ForegroundProcess.FindExeName((uint)self.Id);
        Assert.Equal(self.ProcessName + ".exe", name, ignoreCase: true);
    }

    [Fact]
    public void MatchesProcess_SupportsCommaAndSemicolonLists()
    {
        const string pattern = "cs2.exe, EscapeFromTarkov; valorant.exe";

        Assert.True(AutoProfileTracker.MatchesProcess(pattern, "EscapeFromTarkov.exe"));
        Assert.True(AutoProfileTracker.MatchesProcess(pattern, "CS2.EXE"));
        Assert.True(AutoProfileTracker.MatchesProcess(pattern, "valorant"));
        Assert.False(AutoProfileTracker.MatchesProcess(pattern, "notepad.exe"));
        Assert.False(AutoProfileTracker.MatchesProcess("", "cs2.exe"));
    }

    [Fact]
    public void Tracker_ActivatesOnMatch_IgnoresSelf_AndRestoresOnUnfocus()
    {
        var desktop = new Profile { Name = "Desktop" };
        var tarkov = new Profile { Name = "Tarkov Night", ProcessName = "EscapeFromTarkov.exe" };
        var profiles = new List<Profile> { desktop, tarkov };
        var tracker = new AutoProfileTracker();

        // Unmatched app -> nothing
        Assert.Equal(AutoSwitchKind.None, tracker.Evaluate("explorer.exe", profiles).Kind);

        // Matched app -> activates Tarkov Night
        var enter = tracker.Evaluate("EscapeFromTarkov.exe", profiles);
        Assert.Equal(AutoSwitchKind.Activate, enter.Kind);
        Assert.Same(tarkov, enter.Profile);

        // Staying in app -> no redundant re-activation
        Assert.Equal(AutoSwitchKind.None, tracker.Evaluate("EscapeFromTarkov.exe", profiles).Kind);

        // Focusing GammaDeck itself -> keeps Tarkov Night active
        Assert.Equal(AutoSwitchKind.None, tracker.Evaluate("GammaDeck.exe", profiles).Kind);

        // Alt-tab to browser -> restores previous state
        var leave = tracker.Evaluate("chrome.exe", profiles);
        Assert.Equal(AutoSwitchKind.RestorePrevious, leave.Kind);
        Assert.Null(tracker.AutoActiveProfile);
    }

    [Fact]
    public void Tracker_RespectsManualOverride_UntilFocusLeavesApp()
    {
        var tarkov = new Profile { Name = "Tarkov Night", ProcessName = "EscapeFromTarkov.exe" };
        var profiles = new List<Profile> { tarkov };
        var tracker = new AutoProfileTracker();

        Assert.Equal(AutoSwitchKind.Activate, tracker.Evaluate("EscapeFromTarkov.exe", profiles).Kind);

        // User presses reset or manual hotkey while in Tarkov
        tracker.NotifyManualAction("EscapeFromTarkov.exe");

        // Auto-switcher must not immediately fight the user while still in Tarkov
        Assert.Equal(AutoSwitchKind.None, tracker.Evaluate("EscapeFromTarkov.exe", profiles).Kind);

        // Once user leaves Tarkov and comes back, auto-switch works again
        Assert.Equal(AutoSwitchKind.None, tracker.Evaluate("explorer.exe", profiles).Kind);
        Assert.Equal(AutoSwitchKind.Activate, tracker.Evaluate("EscapeFromTarkov.exe", profiles).Kind);
    }

    [Fact]
    public void Tracker_SwitchesDirectlyBetweenTwoMatchedApps()
    {
        var tarkov = new Profile { Name = "Tarkov", ProcessName = "EscapeFromTarkov.exe" };
        var cs2 = new Profile { Name = "CS2", ProcessName = "cs2.exe" };
        var profiles = new List<Profile> { tarkov, cs2 };
        var tracker = new AutoProfileTracker();

        Assert.Same(tarkov, tracker.Evaluate("EscapeFromTarkov.exe", profiles).Profile);
        var switchToCs = tracker.Evaluate("cs2.exe", profiles);
        Assert.Equal(AutoSwitchKind.Activate, switchToCs.Kind);
        Assert.Same(cs2, switchToCs.Profile);
    }

    [Theory]
    [InlineData("", "HuntGame.exe", "HuntGame.exe")]
    [InlineData("a.exe", "HuntGame.exe", "a.exe, HuntGame.exe")]
    [InlineData("a.exe, huntgame", "HuntGame.exe", "a.exe")]
    [InlineData("a.exe; b.exe,", "b.exe", "a.exe")]
    public void Toggle_AddsOrRemovesOneName(string rule, string exe, string expected) =>
        Assert.Equal(expected, RunningApps.Toggle(rule, exe));

    [Fact]
    public void RunningApps_ListsEachProgramOnceWithoutItself()
    {
        var apps = RunningApps.List();
        Assert.Equal(apps.Count, apps.Select(a => a.ExeName.ToLowerInvariant()).Distinct().Count());
        Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Title)));
        Assert.DoesNotContain(apps, a => a.ExeName.Equals("explorer.exe", System.StringComparison.OrdinalIgnoreCase));
    }
}
