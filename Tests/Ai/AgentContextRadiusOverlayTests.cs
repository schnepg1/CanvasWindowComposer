using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentContextRadiusOverlayTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    public void LayoutSharesDpiProjectionAndKeepsNodeControlsExclusive(double dpi)
        => WorkspaceViewTests.OnSta(() =>
        {
            var view = new CanvasViewTransform(-75, 30, 0.8, new(-1100, -200, 1100, 700), dpi, dpi);
            var circle = new AgentContextCircle(view.LocalToWorld(new(375, 250)), 200);
            var projected = AgentContextRadiusOverlay.Project(circle, view);
            Assert.Equal(320 / dpi, projected.Width, 8);
            Assert.Equal(375 / dpi, projected.X + projected.Width / 2, 8);
            Assert.Equal(250 / dpi, projected.Y + projected.Height / 2, 8);
            Assert.True(AgentContextRadiusOverlay.HitHandle(circle.Center, view, new(375 / dpi + 5, 250 / dpi)));
            Assert.False(AgentContextRadiusOverlay.HitHandle(circle.Center, view, new(375 / dpi + 7, 250 / dpi)));

            var center = circle.Center;
            var path = new AgentCablePath(new AgentCableCurve(new(center.X - 50, center.Y), center, center, center));
            var pose = new AgentCablePose(new(Guid.NewGuid(), AgentPlugKind.Context), new(-1000, -100, 500, 220),
                path, 1, 1, 1, true, false, null);
            var viewport = new Rect(0, 0, 1100 / dpi, 700 / dpi);
            Assert.True(AgentPlugNodeLayout.TryProject(pose, view, viewport, out var node));
            double s = view.Zoom;
            Assert.Equal(new Rect(node.Anchor.X + 176 * s, node.Anchor.Y + 8 * s, 28 * s, 28 * s), node.Search);
            Assert.Equal(new Rect(node.Anchor.X + 8 * s, node.Anchor.Y + 7 * s, 30 * s, 30 * s), node.Pinboard);
            Assert.False(node.Search.IntersectsWith(node.Tray));
            Assert.False(node.Search.IntersectsWith(node.Eject));
            Assert.False(node.Pinboard.IntersectsWith(node.Tray));
            Assert.False(node.Grip.IntersectsWith(node.Search));
            Assert.False(AgentPlugNodeLayout.TryProject(pose with { CardBounds = new(0, 0, 100, 60) }, view, viewport, out _));
            Assert.False(AgentPlugNodeLayout.TryProject(pose with { ShowNode = false }, view, viewport, out _));
        });

    [Fact]
    public void PanelUsesTheSameClampedRectanglesForPaintingAndHitTesting()
    {
        var area = new Rect(80, 30, 465, 350);
        var panel = AgentContextPanelLayout.Create(area);
        Assert.Equal(new Rect(120.5, 296, 384, 72), panel.Bounds);
        Assert.Equal(area.Bottom - 12, panel.Bounds.Bottom);
        Assert.Equal(new Size(104, 28), panel.Confirm.Size);
        Assert.Equal(8, panel.Cancel.Left - panel.Confirm.Right);
        Assert.Equal(AgentContextPanelHit.Confirm, panel.Hit(panel.Confirm.TopLeft));
        Assert.Equal(AgentContextPanelHit.Cancel, panel.Hit(panel.Cancel.TopLeft));
        Assert.Equal(AgentContextPanelHit.Panel, panel.Hit(panel.Bounds.TopLeft));
        Assert.Equal(AgentContextPanelHit.None, panel.Hit(area.TopLeft));
        var narrow = AgentContextPanelLayout.Create(new(0, 0, 220, 200));
        Assert.True(narrow.Confirm.IsEmpty);
        Assert.True(narrow.Cancel.IsEmpty);
        Assert.Equal(AgentContextPanelHit.Panel, narrow.Hit(narrow.Bounds.TopLeft));
        Assert.True(AgentContextPanelLayout.Create(new(0, 0, 18, 12)).Bounds.IsEmpty);
    }

    [Fact]
    public void SurfaceClipsAndPaintsPassiveCircleBelowChromeAndDraftAboveItWithoutAnimation()
        => WorkspaceViewTests.OnSta(() =>
        {
            const int width = 300, height = 260;
            var viewport = new Rect(0, 0, width, height);
            var surface = new OverviewAnnotationSurface();
            // The pixel assertions below target a 96-DPI bitmap, independent of the test monitor.
            VisualTreeHelper.SetRootDpi(surface, new DpiScale(1, 1));
            surface.SetDrawingLayers([new MissionCardLayer(() => [], _ => null, _ => null), new CoverLayer()]);
            var circle = new AgentContextCircle(new(20, 130), 110);
            var frame = OverviewAnnotationSnapshot.Create([], 0, 0, 1,
                new(0, 0, width, height), null, false, showHints: false);
            surface.Update(frame with { AgentContextCircles = [circle] });
            surface.Measure(viewport.Size);
            surface.Arrange(viewport);
            surface.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            Assert.Equal(new byte[] { 0, 0, 255, 255 }, Pixel(bitmap, 130, 130));
            Assert.Contains(Enumerable.Range(18, 5), y => Pixel(bitmap, 20, y)[3] > 0);
            Assert.Contains(Descendants(VisualTreeHelper.GetDrawing(surface)),
                drawing => drawing is DrawingGroup { ClipGeometry.Bounds: var bounds } && bounds == viewport);
            Assert.False(surface.HasAnimatedFrameContent);

            surface.Update(frame with { AgentContextDraft = circle });
            surface.UpdateLayout();
            bitmap.Clear();
            bitmap.Render(surface);
            Assert.NotEqual(new byte[] { 0, 0, 255, 255 }, Pixel(bitmap, 130, 130));
            Assert.Equal(255, Pixel(bitmap, 20, 130)[3]);
            Assert.False(surface.HasAnimatedFrameContent);
        });

    private static byte[] Pixel(RenderTargetBitmap bitmap, int x, int y)
    {
        var bytes = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
        return bytes;
    }

    private static IEnumerable<Drawing> Descendants(Drawing drawing) => drawing is DrawingGroup group
        ? new[] { drawing }.Concat(group.Children.SelectMany(Descendants)) : [drawing];

    private sealed class CoverLayer : IOverviewAnnotationLayer
    {
        public void Draw(DrawingContext dc, OverviewAnnotationContext context) =>
            dc.DrawRectangle(Brushes.Red, null, new Rect(120, 120, 24, 24));
    }
}
