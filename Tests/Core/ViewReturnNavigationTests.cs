using System;
using System.Collections.Generic;
using Xunit;
using Canvas = CanvasDesktop.Core.Canvas;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class ViewReturnNavigationTests
{
    private static readonly IntPtr App = (IntPtr)42;

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void DoubleAltQReturnsToCanvasViewBeforeShellSelection()
        => WithOverview((canvas, overview, input) =>
        {
            overview.TransitionTo(OverviewMode.Zooming);
            var before = overview.ViewCamera;
            input.RaiseWindowSelected(App);
            Assert.Equal(OverviewMode.Hidden, overview.CurrentMode);
            Assert.NotEqual(before, canvas.Camera);

            input.RaiseOverviewHotkey();
            input.RaiseOverviewHotkey();

            Assert.Equal(OverviewMode.Zooming, overview.CurrentMode);
            Assert.Equal(before, overview.ViewCamera);
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void DoubleAltQReturnsToDesktopViewBeforeShellSelection()
        => WithOverview((canvas, overview, input) =>
        {
            canvas.LoadState(new() { CamX = 123, CamY = 456, Zoom = 1,
                Windows = new Dictionary<IntPtr, WorldRect>(canvas.Windows) });
            var before = canvas.Camera;
            input.RaiseWindowSelected(App);
            Assert.Equal(OverviewMode.Hidden, overview.CurrentMode);
            Assert.NotEqual(before, canvas.Camera);

            input.RaiseOverviewHotkey();
            input.RaiseOverviewHotkey();

            Assert.Equal(OverviewMode.Hidden, overview.CurrentMode);
            Assert.Equal(before, canvas.Camera);
        });

    private static void WithOverview(Action<Canvas, OverviewManager, FakeInputRouter> action)
        => WorkspaceViewTests.OnSta(() =>
        {
            Assert.True(GridRenderer.CompileShaders());
            var canvas = new Canvas();
            canvas.LoadState(new() { CamX = -1000, CamY = -500, Zoom = .25, Windows = new() });
            var api = new FakeWindowApi();
            var input = new FakeInputRouter();
            var screens = new FakeScreens();
            var config = new FakeAppConfig { AnimateWindowNavigation = false, EnableStartupIntro = false };
            using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
            api.AddWindow(App, 100, 200, 800, 600, title: "App");
            canvas.SetWindow(App, 7000, 4000, 800, 600);
            using var overview = new OverviewManager(canvas, wm, api, input, config, screens,
                dwm: new FakeDwmThumbnailApi(), prefersReducedStartupMotion: () => false);
            using var foreground = new ForegroundCoordinator(canvas, overview, input, new FakeClock(10000), screens);
            action(canvas, overview, input);
        });
}
