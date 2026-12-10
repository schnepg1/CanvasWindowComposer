using System;
using CanvasDesktop.Core;
using CanvasDesktop.Overlays;
using CanvasDesktop.Platform;
using CanvasDesktop.Workspace;

namespace CanvasDesktop.Tests;

public class GuidianNavigationTests
{
    private static readonly Guid Desktop = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly ScreenRect Screen = new(0, 0, 1200, 800);
    private const string Issuer = "https://guidian.test";
    private static WorkspaceItem Place(double x = 0, string url = "https://guidian.test/roadmap") => new()
    {
        DesktopId = Desktop, Placement = WorkspacePlacement.Deliberate,
        Bounds = new WorldRect { X = x, Y = 0, W = 400, H = 300 }, WebResource = new WebResource(url)
    };

    [Theory]
    [InlineData("https://guidian.test/path?q=1", true)]
    [InlineData("https://GUIDIAN.test:443/", true)]
    [InlineData("http://guidian.test/", false)]
    [InlineData("https://guidian.test:444/", false)]
    [InlineData("https://guidian.test.evil/", false)]
    [InlineData("https://guidian.test@evil.test/", false)]
    [InlineData("https://user@guidian.test/", false)]
    [InlineData("not a url", false)]
    public void RequiresExactHttpsOrigin(string url, bool expected)
        => Assert.Equal(expected, GuidianNavigation.Eligible(Place(url: url), Desktop, Issuer));

    [Fact]
    public void ExcludesUnreliableAndUnavailablePlaces()
    {
        var p = Place();
        p.WebResource = null; p.Target = Issuer; p.Title = Issuer;
        Assert.False(GuidianNavigation.Eligible(p, Desktop, Issuer));
        p.WebResource = new WebResource(Issuer); p.DesktopId = Guid.NewGuid();
        Assert.False(GuidianNavigation.Eligible(p, Desktop, Issuer));
        p.DesktopId = Desktop; p.Bounds = p.Bounds with { InInventory = true };
        Assert.False(GuidianNavigation.Eligible(p, Desktop, Issuer));
        p.Bounds = p.Bounds with { InInventory = false, PinnedToScreen = true };
        Assert.False(GuidianNavigation.Eligible(p, Desktop, Issuer));
        p.Bounds = p.Bounds with { PinnedToScreen = false }; p.Placement = WorkspacePlacement.Temporary;
        Assert.False(GuidianNavigation.Eligible(p, Desktop, Issuer));
    }

    [Fact]
    public void SelectsNearestAndBreaksTiesById()
    {
        var left = Place(0); var right = Place(800); var far = Place(5000);
        left.Id = Guid.Parse("00000000-0000-0000-0000-000000000002");
        right.Id = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var camera = new CanvasCamera(0, 0, 1);
        var state = new GuidianNavigation();
        state.Refresh([far, left, right], Desktop, Issuer);
        Assert.Equal(right.Id, state.Nearest(camera, Screen)!.Value.Id);
        Assert.Equal(left.Id, state.Nearest(camera with { X = -300 }, Screen)!.Value.Id);
        state.Refresh([], Desktop, Issuer);
        Assert.False(state.HasPlaces);
        Assert.Null(state.Nearest(camera, Screen));
    }

    [Fact]
    public void ReturnOnlyNearDestinationAndKeepsExactStartingCamera()
    {
        var state = new GuidianNavigation(); var place = Place(2000);
        var start = new CanvasCamera(12.345, -98.765, 0.321);
        state.Refresh([place], Desktop, Issuer);
        var selected = state.Nearest(start, Screen)!.Value;
        var target = state.BeginFocus(selected, Desktop, start, Screen);
        Assert.False(state.CanReturn(start, Screen));
        Assert.True(state.CanReturn(target, Screen));
        // Zoom about the viewport center, then pan by 100 screen pixels.
        double zoom = target.Zoom * 1.15;
        var nearby = new CanvasCamera(
            place.Bounds.X + place.Bounds.W / 2 - (Screen.X + Screen.Width / 2.0) / zoom + 100 / zoom,
            place.Bounds.Y + place.Bounds.H / 2 - (Screen.Y + Screen.Height / 2.0) / zoom - 80 / zoom,
            zoom);
        Assert.True(state.CanReturn(nearby, Screen));
        Assert.False(state.CanReturn(nearby with { X = nearby.X + Screen.Width / zoom }, Screen));
        Assert.False(state.CanReturn(nearby with { Zoom = target.Zoom * 0.4 }, Screen));
        Assert.Equal(start, state.StartingCamera);
        state.Clear();
        Assert.Null(state.StartingCamera);
    }

    [Fact]
    public void BothFlightsIgnoreRepeatedClicksAndReturnKeepsOriginUntilCompletion()
    {
        var state = new GuidianNavigation(); var place = Place(2000);
        var start = new CanvasCamera(12.345, -98.765, 0.321);
        state.Refresh([place], Desktop, Issuer);
        state.BeginFocus(state.Nearest(start, Screen)!.Value, Desktop, start, Screen);
        var outbound = new object();
        state.TrackFlight(outbound, returning: false);
        Assert.True(state.IsFlightActive(outbound));
        state.EndFlight(outbound, completed: true);
        Assert.Equal(start, state.StartingCamera);
        var returning = new object();
        state.TrackFlight(returning, returning: true);
        Assert.True(state.IsFlightActive(returning));
        Assert.True(state.IsFlightActive(returning));
        Assert.Equal(start, state.StartingCamera);
        state.EndFlight(outbound, completed: true);
        Assert.Equal(start, state.StartingCamera);
        state.EndFlight(returning, completed: true);
        Assert.Null(state.StartingCamera);
    }

    [Fact]
    public void ImmediateReturnAndCancelledReturnHandleOriginCorrectly()
    {
        var state = new GuidianNavigation(); var place = Place(2000);
        var start = new CanvasCamera(0, 0, 1);
        state.Refresh([place], Desktop, Issuer);
        state.BeginFocus(state.Nearest(start, Screen)!.Value, Desktop, start, Screen);
        var flight = new object();
        state.TrackFlight(flight, returning: true);
        state.EndFlight(flight, completed: false);
        Assert.Equal(start, state.StartingCamera);
        state.TrackFlight(null, returning: true);
        Assert.Null(state.StartingCamera);
    }

    [Fact]
    public void MovingAndResizingPlaceUpdatesBoundsAndPreservesOrigin()
    {
        var state = new GuidianNavigation(); var place = Place(2000);
        var start = new CanvasCamera(0, 0, 1);
        state.Refresh([place], Desktop, Issuer);
        var originalTarget = state.BeginFocus(state.Nearest(start, Screen)!.Value, Desktop, start, Screen);
        place.Bounds = place.Bounds with { X = 6000, W = 800, H = 600 };
        state.Refresh([place], Desktop, Issuer);
        Assert.Equal(start, state.StartingCamera);
        Assert.False(state.CanReturn(originalTarget, Screen));
        var fit = ZoneGeometry.Fit(place.Bounds, Screen);
        Assert.True(state.CanReturn(new CanvasCamera(fit.X, fit.Y, fit.Zoom), Screen));
    }

    [Fact]
    public void UsesCurrentViewportAfterDisplayChange()
    {
        var state = new GuidianNavigation(); var place = Place(2000);
        state.Refresh([place], Desktop, Issuer);
        var start = new CanvasCamera(0, 0, 1);
        var target = state.BeginFocus(state.Nearest(start, Screen)!.Value, Desktop, start, Screen);
        Assert.True(state.CanReturn(target, Screen));
        var changed = new ScreenRect(3000, 0, 1200, 800);
        Assert.False(state.CanReturn(target, changed));
        var centered = target with { X = target.X - 3000 / target.Zoom };
        Assert.True(state.CanReturn(centered, changed));
    }

    [Fact]
    public void ClearsWhenDesktopPlaceOrEligibilityChanges()
    {
        var state = new GuidianNavigation(); var place = Place(); var start = new CanvasCamera(0, 0, 1);
        state.Refresh([place], Desktop, Issuer);
        state.BeginFocus(state.Nearest(start, Screen)!.Value, Desktop, start, Screen);
        state.Refresh([place], Guid.NewGuid(), Issuer);
        Assert.Null(state.StartingCamera);
        state.Refresh([place], Desktop, Issuer);
        state.BeginFocus(state.Nearest(start, Screen)!.Value, Desktop, start, Screen);
        state.Refresh([], Desktop, Issuer);
        Assert.Null(state.StartingCamera);
        state.Refresh([place], Desktop, Issuer);
        state.BeginFocus(state.Nearest(start, Screen)!.Value, Desktop, start, Screen);
        place.WebResource = new WebResource("https://other.test");
        state.Refresh([place], Desktop, Issuer);
        Assert.Null(state.StartingCamera);
    }

    [Fact]
    public void WindowOriginSurvivesWorkspaceRefreshAndTracksLiveBounds()
    {
        var state = new GuidianNavigation();
        var start = new CanvasCamera(12.345, -98.765, 0.321);
        var handle = new IntPtr(4242);
        var bounds = new WorldRect { X = 2000, Y = 0, W = 400, H = 300 };
        state.BeginWindowFocus(handle, bounds, Desktop, start);

        Assert.Equal(start, state.StartingCamera);
        Assert.Equal(handle, state.WindowTarget);

        // Ordinary workspace refreshes must not clear a tracked-window origin.
        state.Refresh([Place(5000)], Desktop, Issuer);
        Assert.Equal(start, state.StartingCamera);
        Assert.Equal(handle, state.WindowTarget);

        var moved = bounds with { X = 6000, W = 800, H = 600 };
        state.RefreshWindowBounds(handle, moved, Desktop);
        Assert.Equal(start, state.StartingCamera);
        var fit = ZoneGeometry.Fit(moved, Screen);
        Assert.True(state.CanReturn(new CanvasCamera(fit.X, fit.Y, fit.Zoom), Screen));
        var oldFit = ZoneGeometry.Fit(bounds, Screen);
        Assert.False(state.CanReturn(new CanvasCamera(oldFit.X, oldFit.Y, oldFit.Zoom), Screen));

        state.RefreshWindowBounds(handle, moved, Guid.NewGuid());
        Assert.Null(state.StartingCamera);
        Assert.Equal(IntPtr.Zero, state.WindowTarget);
    }

    [Fact]
    public void WindowOriginClearsWhenWindowIsNoLongerTracked()
    {
        var state = new GuidianNavigation();
        var start = new CanvasCamera(0, 0, 1);
        var handle = new IntPtr(4242);
        state.BeginWindowFocus(handle, new WorldRect { X = 2000, Y = 0, W = 400, H = 300 }, Desktop, start);

        state.RefreshWindowBounds(handle, null, Desktop);

        Assert.Null(state.StartingCamera);
        Assert.Equal(IntPtr.Zero, state.WindowTarget);
    }

    [Fact]
    public void WindowOriginKeepsReturnThroughOutboundFlightCompletion()
    {
        var state = new GuidianNavigation();
        var start = new CanvasCamera(0, 0, 1);
        var handle = new IntPtr(4242);
        state.BeginWindowFocus(handle, new WorldRect { X = 2000, Y = 0, W = 400, H = 300 }, Desktop, start);
        var outbound = new object();
        state.TrackFlight(outbound, returning: false);
        state.EndFlight(outbound, completed: true);
        Assert.Equal(start, state.StartingCamera);
        Assert.Equal(handle, state.WindowTarget);
    }

    [Theory]
    [InlineData(400, 300)]
    [InlineData(5000, 4000)]
    [InlineData(60, 40)]
    public void WindowOriginCanReturnFromDesktopLandingRegardlessOfWindowSize(double w, double h)
    {
        var state = new GuidianNavigation();
        var start = new CanvasCamera(0, 0, 1);
        var handle = new IntPtr(4242);
        var bounds = new WorldRect { X = 2000, Y = 0, W = w, H = h };
        state.BeginWindowFocus(handle, bounds, Desktop, start);

        // NavigateToWindow centers the window at desktop zoom (1.0) before hiding
        // the overview, so reopening the overview must still offer Return.
        double landingX = bounds.X + bounds.W / 2 - (Screen.X + Screen.Width / 2.0);
        double landingY = bounds.Y + bounds.H / 2 - (Screen.Y + Screen.Height / 2.0);
        var landing = new CanvasCamera(landingX, landingY, 1);
        Assert.True(state.CanReturn(landing, Screen));
        Assert.False(state.CanReturn(landing with { X = landing.X + 10000 }, Screen));
    }
}
