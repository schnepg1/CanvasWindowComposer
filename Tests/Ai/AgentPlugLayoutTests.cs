using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentPlugLayoutTests
{
    [Theory]
    [InlineData(160, 50)]
    [InlineData(280, 140)]
    [InlineData(280, 340)]
    public void BadgeAndSocketsUseApprovedAnchorsAndClearExistingControls(double width, double height)
    {
        var layout = new AgentCardLayout(new Rect(100, 100, width, height));
        var gear = layout.PlugGearRect!.Value;
        Assert.Equal(new Rect(94, 84, 24, 24), gear);
        Assert.Equal(2, layout.AvatarRect!.Value.Top - gear.Bottom);
        var controls = new[] { layout.AvatarRect, layout.PlayStopRect, layout.TitleRect, layout.CloseRect,
            layout.TelemetryRect, layout.EnvironmentRect, layout.ConsoleToggleRect, layout.TerminalDrawerRect }
            .OfType<Rect>().ToArray();
        Point[] anchors = [new(100 + width / 2, 100), new(100 + width, 100 + height / 2),
            new(100 + width / 2, 100 + height), new(100, 100 + height / 2)];
        Vector[] normals = [new(0, -1), new(1, 0), new(0, 1), new(-1, 0)];
        string[] colors = ["#FFF59E0B", "#FF10B981", "#FF8B5CF6", "#FFEF4444"];
        for (int i = 0; i < anchors.Length; i++)
        {
            var socket = AgentCardLayout.PlugSockets[i];
            Assert.Equal(anchors[i], layout.SocketAnchor(socket));
            Assert.Equal(anchors[i] + normals[i] * 10, layout.SocketCenter(socket, 1));
            Assert.Equal(colors[i], socket.Color.ToString());
            foreach (double progress in new[] { .01, .5, 1, 1.12 })
                Assert.All(controls, control => Assert.False(control.IntersectsWith(layout.SocketRect(socket, progress))));
        }
        Assert.Null(new AgentCardLayout(new Rect(0, 0, 159.9, height)).PlugGearRect);
        Assert.Null(new AgentCardLayout(new Rect(0, 0, width, 49.9)).PlugGearRect);
    }

    [Fact]
    public void GearRotatesOnlyItsGlyphAtBothEndpoints()
        => WorkspaceViewTests.OnSta(() =>
        {
            var layout = new AgentCardLayout(new Rect(100, 100, 280, 140));
            var gear = layout.PlugGearRect!.Value;
            foreach (bool expanded in new[] { false, true })
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    AgentPlugRenderer.Draw(dc, layout, gear, AgentPlugAnimationSample.Settled(expanded));
                var children = visual.Drawing.Children;
                var panel = Assert.IsType<GeometryDrawing>(children[^2]);
                Assert.Equal(gear, panel.Bounds);
                var center = Assert.IsType<TranslateTransform>(Assert.IsType<DrawingGroup>(children[^1]).Transform);
                Assert.Equal(gear.Left + 12, center.X);
                var glyph = Assert.IsType<DrawingGroup>(Assert.IsType<DrawingGroup>(children[^1]).Children[0]);
                Assert.Equal(expanded ? 90 : 0, Assert.IsType<RotateTransform>(glyph.Transform).Angle);
                Assert.InRange(glyph.Bounds.Width, 0, 14);
                Assert.InRange(glyph.Bounds.Height, 0, 14);
            }
        });

    [Theory]
    [InlineData(-294, 80, 280, 140, true)] // The right socket is the only visible element.
    [InlineData(80, 206, 280, 140, true)] // The gear extends into the viewport above the body.
    [InlineData(80, 206, 159, 140, false)]
    [InlineData(80, 206, 280, 60, false)]
    public void SurfaceKeepsOutsideChromeAndClipsToViewport(double x, double y, double width, double height, bool visible)
        => WorkspaceViewTests.OnSta(() =>
        {
            var card = AgentPlugStateTests.Card(Guid.NewGuid(), x, y, width, height) with { AgentPlugs = new(true) };
            var layer = new MissionCardLayer(() => [new(card)], _ => null, _ => null);
            var surface = new OverviewAnnotationSurface();
            surface.SetDrawingLayers([layer]);
            surface.Update(OverviewAnnotationSnapshot.Create([], 0, 0, 1, new(0, 0, 200, 200), null, false, showHints: false));
            surface.Measure(new Size(200, 200));
            surface.Arrange(new Rect(0, 0, 200, 200));
            var bitmap = new RenderTargetBitmap(210, 210, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var pixels = new byte[210 * 210 * 4];
            bitmap.CopyPixels(pixels, 210 * 4, 0);
            bool PixelVisible(int px, int py) => pixels[(py * 210 + px) * 4 + 3] != 0;
            Assert.Equal(visible, x < 0 ? PixelVisible(1, 150) : PixelVisible(85, 194));
            Assert.False(PixelVisible(205, 150));
            Assert.False(PixelVisible(85, 205));
        });
}
