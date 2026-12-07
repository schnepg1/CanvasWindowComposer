using System.Collections.Generic;
using CanvasDesktop.Overlays;
using Xunit;

namespace CanvasDesktop.Tests;

public class TerminalPlacementTests
{
    private static PlacementMonitor Monitor(int x, int y, int width, int height, int dpi = 96, bool primary = false) =>
        new(new ScreenRect(x, y, width, height), new ScreenRect(x, y, width, height), dpi, primary);

    private static PlacementMonitor WithTaskbar(PlacementMonitor monitor, int taskbarHeight) =>
        monitor with
        {
            WorkingArea = new ScreenRect(monitor.WorkingArea.X, monitor.WorkingArea.Y,
                monitor.WorkingArea.Width, monitor.WorkingArea.Height - taskbarHeight)
        };

    [Fact]
    public void MonitorFor_PicksTheMonitorShowingMostOfTheCard()
    {
        var monitors = new List<PlacementMonitor> { Monitor(0, 0, 1920, 1080), Monitor(1920, 0, 1920, 1080) };

        // 120 px on the left monitor, 280 px on the right one.
        Assert.Equal(1, TerminalPlacement.MonitorFor(1800, 200, 400, 300, monitors));

        // Mirrored: 280 px on the left monitor, 120 px on the right one.
        Assert.Equal(0, TerminalPlacement.MonitorFor(1640, 200, 400, 300, monitors));
    }

    [Fact]
    public void MonitorFor_MeasuresAgainstTheWorkingAreaSoTaskbarsAreNotClaimed()
    {
        // The lower monitor starts at y=1080; the upper one only reaches y=1040 once its
        // 40 px taskbar is excluded, so a card at y=1050 belongs to the lower monitor.
        var monitors = new List<PlacementMonitor>
        {
            WithTaskbar(Monitor(0, 0, 1920, 1080), 40),
            Monitor(0, 1080, 1920, 1080)
        };

        Assert.Equal(1, TerminalPlacement.MonitorFor(100, 1050, 400, 500, monitors));
    }

    [Fact]
    public void MonitorFor_TiesKeepTheFirstMonitor()
    {
        var monitors = new List<PlacementMonitor> { Monitor(0, 0, 1920, 1080), Monitor(1920, 0, 1920, 1080) };

        // Straddling the seam exactly: 200 px of the 400 px card on each monitor.
        Assert.Equal(0, TerminalPlacement.MonitorFor(1720, 200, 400, 300, monitors));
    }

    [Fact]
    public void MonitorFor_NoMonitorsReportsNone() =>
        Assert.Equal(-1, TerminalPlacement.MonitorFor(0, 0, 400, 300, new List<PlacementMonitor>()));

    [Fact]
    public void PrimaryPlacement_PrefersThePrimaryMonitor()
    {
        var monitors = new List<PlacementMonitor>
        {
            Monitor(0, 0, 1920, 1080),
            Monitor(1920, 0, 2560, 1440, dpi: 144, primary: true)
        };

        var chosen = TerminalPlacement.PrimaryPlacement(monitors);

        Assert.True(chosen.Primary);
        Assert.Equal(2560, chosen.WorkingArea.Width);
    }

    [Fact]
    public void PrimaryPlacement_FallsBackToTheFirstMonitor()
    {
        var monitors = new List<PlacementMonitor> { Monitor(0, 0, 1280, 720), Monitor(1280, 0, 1280, 720) };

        Assert.Equal(1280, TerminalPlacement.PrimaryPlacement(monitors).WorkingArea.Width);
    }

    [Fact]
    public void PrimaryPlacement_NoMonitorsFallsBackToTheDefaultBox()
    {
        Assert.Equal(96, TerminalPlacement.PrimaryPlacement(new List<PlacementMonitor>()).DeviceDpi);
        Assert.Equal(1920, TerminalPlacement.NoMonitor.Bounds.Width);
    }

    [Fact]
    public void MissionWindowRect_ExpandedBoxScalesWithDpi()
    {
        var area = new ScreenRect(0, 0, 2560, 1440);

        var rect = TerminalPlacement.MissionWindowRect(area, 144, 100, 200, collapsed: false);

        Assert.Equal(1140, rect.Width);  // 760 * 1.5
        Assert.Equal(840, rect.Height);  // 560 * 1.5
        Assert.Equal(100, rect.X);
        Assert.Equal(200, rect.Y);
    }

    [Fact]
    public void MissionWindowRect_CollapsedBoxIsSmallerAndScalesWithDpi()
    {
        var area = new ScreenRect(0, 0, 2560, 1440);

        var at96 = TerminalPlacement.MissionWindowRect(area, 96, 100, 200, collapsed: true);
        var at144 = TerminalPlacement.MissionWindowRect(area, 144, 100, 200, collapsed: true);

        Assert.Equal(460, at96.Width);
        Assert.Equal(475, at96.Height);
        Assert.Equal(690, at144.Width);  // 460 * 1.5
        Assert.Equal(712, at144.Height); // 475 * 1.5 = 712.5, rounded half to even
    }

    [Fact]
    public void MissionWindowRect_ClampsToTheBottomRightOfTheWorkingArea()
    {
        var area = new ScreenRect(0, 0, 1920, 1080);

        var rect = TerminalPlacement.MissionWindowRect(area, 96, 1800, 900, collapsed: false);

        Assert.Equal(1920 - 760, rect.X);
        Assert.Equal(1080 - 560, rect.Y);
        Assert.Equal(760, rect.Width);
        Assert.Equal(560, rect.Height);
    }

    [Fact]
    public void MissionWindowRect_ClampsToANonZeroOriginMonitor()
    {
        // Secondary monitor to the right of the primary: a card at x=1900 must not place the
        // window into the primary monitor's pixels.
        var area = new ScreenRect(1920, 0, 1920, 1080);

        var rect = TerminalPlacement.MissionWindowRect(area, 96, 1900, 100, collapsed: false);

        Assert.Equal(1920, rect.X);
        Assert.Equal(1920 + 1920 - 760, TerminalPlacement.MissionWindowRect(area, 96, 5000, 100, collapsed: false).X);
    }

    [Fact]
    public void MissionWindowRect_ShrinksWhenTheDpiBoxExceedsTheMonitor()
    {
        // 200% DPI would ask for 1520x1120 on a 1280x720 monitor.
        var area = new ScreenRect(0, 0, 1280, 720);

        var rect = TerminalPlacement.MissionWindowRect(area, 192, 0, 0, collapsed: false);

        Assert.Equal(1280, rect.Width);
        Assert.Equal(720, rect.Height);
        Assert.Equal(0, rect.X);
        Assert.Equal(0, rect.Y);
    }

    [Fact]
    public void CardTooShortToDraw_Treats180PixelsAsDrawable()
    {
        Assert.True(TerminalPlacement.CardTooShortToDraw(100, 279.9));
        Assert.False(TerminalPlacement.CardTooShortToDraw(100, 280));

        // The measurement is order independent: a card whose bottom sits above its top is
        // still only 100 px tall.
        Assert.True(TerminalPlacement.CardTooShortToDraw(300, 200));
        Assert.False(TerminalPlacement.CardTooShortToDraw(300, 120));
    }
}
