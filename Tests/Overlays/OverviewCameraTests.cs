using System;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class OverviewCameraTests
{
    [Theory]
    [InlineData(1, .15, .85)]
    [InlineData(.5, .30, .35)]
    [InlineData(1, .80, .20)]
    [InlineData(.03, .80, .006)]
    [InlineData(.02, .15, .017)]
    [InlineData(.002, .15, .002)]
    [InlineData(1, 0, 1)]
    public void ShortcutZoomOutPreservesScreenCenterAndRespectsZoomLimits(double zoom, double amount, double expected)
    {
        var cam = MakeCamera(); cam.SetTo(700.25, -300.5, zoom);
        var before = cam.WorldFromVirtual(960, 540);
        cam.ZoomOutForShortcut(amount);
        Assert.Equal(expected, cam.Zoom, 10);
        var after = cam.WorldFromVirtual(960, 540);
        Assert.Equal(before.x, after.x, 8);
        Assert.Equal(before.y, after.y, 8);
    }

    private static OverviewCamera MakeCamera()
    {
        var screens = new FakeScreens();
        screens.Virtual = new ScreenRect(0, 0, 1920, 1080);
        return new OverviewCamera(screens);
    }

    [Fact]
    public void PanByVirtual_AtZoom1_TranslatesByPixels()
    {
        var cam = MakeCamera();
        cam.PanByVirtual(40, -20);
        Assert.Equal(-40, cam.X);
        Assert.Equal(20, cam.Y);
    }

    [Fact]
    public void PanByVirtual_AtZoomHalf_DoublesEffectiveDelta()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, 0.5);
        cam.PanByVirtual(40, 0);
        // dx / zoom = 40 / 0.5 = 80
        Assert.Equal(-80, cam.X);
    }

    [Fact]
    public void PanByVirtual_PreservesSmallTrackpadDeltas()
    {
        var cam = MakeCamera();
        cam.SetTo(20, 30, 0.5);
        cam.PanByVirtual(0.25, -0.5);
        Assert.Equal(19.5, cam.X);
        Assert.Equal(31, cam.Y);
    }

    [Fact]
    public void ZoomToCursor_ChangesZoomAndKeepsCursorFixed()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, 0.5);

        // Pre-zoom: world point under cursor (100, 100)
        var (preWx, preWy) = cam.WorldFromVirtual(100, 100);

        bool changed = cam.ZoomToCursor(100, 100, 1);
        Assert.True(changed);

        // Post-zoom: world point under same cursor pixel should be unchanged
        var (postWx, postWy) = cam.WorldFromVirtual(100, 100);
        Assert.InRange(Math.Abs(preWx - postWx), 0, 1e-9);
        Assert.InRange(Math.Abs(preWy - postWy), 0, 1e-9);
    }

    [Fact]
    public void ZoomToCursor_ClampsToZoomMin()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, OverviewCamera.ZoomMin);
        bool changed = cam.ZoomToCursor(0, 0, -100);
        Assert.False(changed);
        Assert.Equal(OverviewCamera.ZoomMin, cam.Zoom);
    }

    [Fact]
    public void ZoomToCursor_ClampsToZoomMax()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, OverviewCamera.ZoomMax);
        bool changed = cam.ZoomToCursor(0, 0, 100);
        Assert.False(changed);
        Assert.Equal(OverviewCamera.ZoomMax, cam.Zoom);
    }

    [Fact]
    public void SetZoomAroundWorldPoint_KeepsWorldPointFixedUnderCursor()
    {
        var cam = MakeCamera();
        cam.SetTo(100, 200, 1.0);
        var (wx, wy) = cam.WorldFromVirtual(400, 300);

        bool changed = cam.SetZoomAroundWorldPoint(400, 300, wx, wy, 0.5);
        Assert.True(changed);
        Assert.Equal(0.5, cam.Zoom);

        var (afterWx, afterWy) = cam.WorldFromVirtual(400, 300);
        Assert.InRange(Math.Abs(wx - afterWx), 0, 1e-9);
        Assert.InRange(Math.Abs(wy - afterWy), 0, 1e-9);
    }

    [Fact]
    public void CenterOnWorld_PutsRectCenterAtScreenCenter()
    {
        var cam = MakeCamera();
        cam.CenterOnWorld(1000, 2000, 400, 300);

        // The center of the world rect (1200, 2150) maps to which virtual pixel?
        // virtual = (world - cam) * zoom
        int vx = (int)((1200 - cam.X) * cam.Zoom);
        int vy = (int)((2150 - cam.Y) * cam.Zoom);
        Assert.InRange(vx, 1920 / 2 - 1, 1920 / 2 + 1);
        Assert.InRange(vy, 1080 / 2 - 1, 1080 / 2 + 1);
    }

    [Fact]
    public void WorldFromVirtual_RoundtripsThroughCamera()
    {
        var cam = MakeCamera();
        cam.SetTo(123, -45, 0.75);
        var (wx, wy) = cam.WorldFromVirtual(200, 100);
        // Inverse: vx = (wx - X) * Zoom
        int vxBack = (int)((wx - cam.X) * cam.Zoom);
        int vyBack = (int)((wy - cam.Y) * cam.Zoom);
        Assert.InRange(vxBack, 199, 201);
        Assert.InRange(vyBack, 99, 101);
    }

    [Fact]
    public void ViewportCamera_AtZoom1_EqualsCameraPosition()
    {
        var cam = MakeCamera();
        cam.SetTo(123, 456, 1.0);
        var (vx, vy) = cam.ViewportCamera;
        Assert.Equal(123, vx);
        Assert.Equal(456, vy);
    }

    [Fact]
    public void ZoomToCursor_AllowsMagnificationWhenMaxZoomIsIncreased()
    {
        var cam = MakeCamera();
        cam.MaxZoom = 3.0;
        cam.SetTo(0, 0, 1.0);
        bool changed = cam.ZoomToCursor(100, 100, 2);
        Assert.True(changed);
        Assert.True(cam.Zoom > 1.0);

        cam.SetTo(0, 0, 3.0);
        bool clamped = cam.ZoomToCursor(100, 100, 10);
        Assert.False(clamped);
        Assert.Equal(3.0, cam.Zoom);
    }

    [Fact]
    public void ViewportCamera_AtZoomTwo_OffsetsByNegativeQuarterVirtualScreen()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, 2.0);
        var (vx, vy) = cam.ViewportCamera;
        Assert.Equal(-480, vx);
        Assert.Equal(-270, vy);
    }

    [Fact]
    public void ViewportCamera_AtZoomHalf_OffsetsByHalfVirtualScreen()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, 0.5);
        var (vx, vy) = cam.ViewportCamera;
        // ox = 1920 * (2 - 1) / 2 = 960
        // oy = 1080 * (2 - 1) / 2 = 540
        Assert.Equal(960, vx);
        Assert.Equal(540, vy);
    }
}
