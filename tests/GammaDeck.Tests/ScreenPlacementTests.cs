using System.Windows;
using Xunit;

namespace GammaDeck.Tests;

public sealed class ScreenPlacementTests
{
    private static readonly Int32Rect Monitor = new(0, 0, 1920, 1080);
    private static readonly Size Panel = new(364, 400);

    [Fact]
    public void BottomTaskbar_PanelSitsAboveTaskbarUnderCursor()
    {
        var work = new Int32Rect(0, 0, 1920, 1032);
        var p = ScreenPlacement.TrayPanelPosition(Monitor, work, new Point(1700, 1060), Panel, 4);
        Assert.Equal(1032 - 400 - 4, p.Y);
        Assert.Equal(1700 - 182, p.X);
    }

    [Fact]
    public void BottomTaskbar_CursorAtCorner_PanelStaysInsideWorkArea()
    {
        var work = new Int32Rect(0, 0, 1920, 1032);
        var p = ScreenPlacement.TrayPanelPosition(Monitor, work, new Point(1915, 1060), Panel, 4);
        Assert.Equal(1920 - 364 - 4, p.X);
    }

    [Fact]
    public void TopTaskbar_PanelSitsBelowTaskbar()
    {
        var work = new Int32Rect(0, 48, 1920, 1032);
        var p = ScreenPlacement.TrayPanelPosition(Monitor, work, new Point(1800, 20), Panel, 4);
        Assert.Equal(52, p.Y);
    }

    [Fact]
    public void LeftTaskbar_PanelSitsRightOfTaskbar()
    {
        var work = new Int32Rect(60, 0, 1860, 1080);
        var p = ScreenPlacement.TrayPanelPosition(Monitor, work, new Point(30, 1000), Panel, 4);
        Assert.Equal(64, p.X);
        Assert.Equal(1080 - 400 - 4, p.Y);
    }

    [Fact]
    public void RightTaskbar_OnSecondMonitor_UsesThatMonitorsCoordinates()
    {
        var monitor = new Int32Rect(1920, 0, 2560, 1440);
        var work = new Int32Rect(1920, 0, 2500, 1440);
        var p = ScreenPlacement.TrayPanelPosition(monitor, work, new Point(4450, 1400), Panel, 4);
        Assert.Equal(1920 + 2500 - 364 - 4, p.X);
        Assert.InRange(p.Y, 0, 1440 - 400);
    }
}
