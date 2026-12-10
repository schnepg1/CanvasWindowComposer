using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentCableRenderingTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void PathBeginsAtDipSocketAndSharesTrimmedEndWithNode(double dpi)
        => WorkspaceViewTests.OnSta(() =>
        {
            var context = Context(new(-800, -200, 800, 600), dpi);
            var bounds = new CanvasRect(-650, -60, 280, 140);
            var pose = Pose(AgentPlugKind.Role, bounds, new(-350, 200), trim: 0.32);
            var layout = AgentCardLayout.FromDip(context.View.WorldToDip(bounds));
            var socket = AgentCardLayout.PlugSockets[0];
            Assert.Equal(layout.SocketCenter(socket, 1), AgentCableRenderer.ProjectDistance(pose, context.View, 0));
            var end = AgentCableRenderer.VisibleEnd(pose, context.View);
            Assert.Equal(end, AgentCableRenderer.ProjectDistance(pose, context.View, pose.VisibleLength));
            Assert.Equal(AgentPlugNodeLayout.For(pose, context.View).Connection, end);

            var shortPose = Pose(AgentPlugKind.Role, bounds, new(-505, -56), trim: 0.15);
            var shortEnd = AgentCableRenderer.VisibleEnd(shortPose, context.View);
            Assert.Equal(shortEnd, AgentCableRenderer.ProjectDistance(shortPose, context.View, shortPose.VisibleLength));
        });

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void AdjacentTraysClearTheOwnerAndAttachOnTheFacingEdge(double dpi)
    {
        var view = new CanvasViewTransform(0, 0, 0.8, new(-800, -200, 1500, 1000), dpi, dpi);
        var card = new CanvasRect(-350, 50, 450, 230);
        var owner = AgentCardLayout.FromDip(view.WorldToDip(card)).Card;
        var layouts = AgentCardLayout.PlugSockets.ToDictionary(socket => socket.Kind, socket =>
        {
            var origin = AgentPlugNodeLayout.AdjacentOrigin(card, socket.Kind, view);
            var pose = Pose(socket.Kind, card, origin);
            var layout = AgentPlugNodeLayout.For(pose, view);
            Assert.False(layout.PaintBounds.IntersectsWith(owner));
            Assert.Equal(layout.Connection, AgentCableRenderer.ProjectDistance(pose, view, pose.VisibleLength));
            Assert.False(layout.Node.Contains(AgentCableRenderer.ProjectDistance(pose, view, pose.VisibleLength * 0.999)));
            Assert.False(layout.Grip.IntersectsWith(layout.Search));
            Assert.False(layout.Grip.IntersectsWith(layout.Tray));
            return layout;
        });

        Assert.True(layouts[AgentPlugKind.Role].PaintBounds.Bottom < owner.Top);
        Assert.True(layouts[AgentPlugKind.Context].PaintBounds.Left > owner.Right);
        Assert.True(layouts[AgentPlugKind.Rules].PaintBounds.Right < owner.Left);
        var brain = layouts[AgentPlugKind.KnowledgeBrain];
        var skills = layouts[AgentPlugKind.Skills];
        Assert.True(brain.PaintBounds.Top > owner.Bottom);
        Assert.True(skills.PaintBounds.Top > owner.Bottom);
        Assert.True(skills.PaintBounds.Left > brain.PaintBounds.Right);

        var role = layouts[AgentPlugKind.Role];
        var context = layouts[AgentPlugKind.Context];
        var rules = layouts[AgentPlugKind.Rules];
        Assert.Equal(role.Node.Bottom, role.Connection.Y);
        Assert.Equal(context.Node.Left, context.Connection.X);
        Assert.Equal(rules.Node.Right, rules.Connection.X);
        Assert.Equal(brain.Node.Top, brain.Connection.Y);
        Assert.Equal(skills.Node.TopLeft, skills.Connection);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void LegacyOverlapAndPartiallyShownTraysClearTheOwner(double dpi)
    {
        var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 1200, 900), dpi, dpi);
        var card = new CanvasRect(400, 300, 360, 250);
        var owner = AgentCardLayout.FromDip(view.WorldToDip(card)).Card;
        var desired = AgentPlugNodeLayout.ToWorld(view, new(owner.Left - AgentPlugNodeLayout.Width + 15, owner.Top + 35));
        var pose = Pose(AgentPlugKind.Rules, card, desired);

        foreach (var trim in new[] { 0.01, 0.4, 0.8, 1.0 })
        {
            var sample = pose with { Trim = trim };
            var layout = AgentPlugNodeLayout.For(sample, view);
            Assert.True(layout.PaintBounds.Right < owner.Left);
            Assert.Equal(layout.Node.Right, layout.Connection.X);
            Assert.Equal(layout.Connection, AgentCableRenderer.ProjectDistance(sample, view, sample.VisibleLength));
        }

        var diagonal = AgentPlugNodeLayout.ToWorld(view,
            new(owner.Left - AgentPlugNodeLayout.Width - 40, owner.Top - AgentPlugNodeLayout.Height - 40));
        var corner = AgentPlugNodeLayout.For(Pose(AgentPlugKind.Rules, card, diagonal), view);
        Assert.Equal(corner.Node.BottomRight, corner.Connection);
    }

    [Fact]
    public void CablePaintsFourRoundedLayersAndPulseMovesTowardTheEnd()
        => WorkspaceViewTests.OnSta(() =>
        {
            var context = Context(new(0, 0, 700, 600));
            var pose = Pose(AgentPlugKind.KnowledgeBrain, new(60, 20, 280, 140), new(200, 480)) with { PulseStart = 0 };
            GeometryDrawing[] At(long time) => Flatten(Draw(dc =>
                AgentCableRenderer.Draw(dc, context with { Timestamp = time }, pose))).OfType<GeometryDrawing>().ToArray();

            var first = At(100);
            var next = At(200);
            Assert.Equal(new[] { 10d, 7d, 5d, 2.5d }, first.Take(4).Select(drawing => drawing.Pen!.Thickness));
            Assert.All(first, drawing => Assert.Equal(PenLineCap.Round, drawing.Pen!.StartLineCap));
            Assert.All(first, drawing => Assert.True(drawing.Pen!.IsFrozen));
            Assert.Equal(Color.FromRgb(22, 24, 33), Assert.IsType<SolidColorBrush>(first[1].Pen!.Brush).Color);
            Assert.Equal(AgentCardLayout.PlugSockets[2].Color, Assert.IsType<SolidColorBrush>(first[3].Pen!.Brush).Color);
            Assert.True(next[4].Bounds.Top > first[4].Bounds.Top);
            Assert.All(next.Skip(4), pulse => Assert.True(pulse.Geometry.Bounds.Bottom <= 480));
        });

    [Theory]
    [InlineData(AgentPlugKind.Role, 1, true)]
    [InlineData(AgentPlugKind.Context, 2, true)]
    [InlineData(AgentPlugKind.KnowledgeBrain, 2, false)]
    [InlineData(AgentPlugKind.Rules, 1, true)]
    [InlineData(AgentPlugKind.Skills, 2, true)]
    public void EachNodeHasItsOwnColorIconAndPassivePlaceholder(AgentPlugKind kind, int iconCount, bool dashed)
        => WorkspaceViewTests.OnSta(() =>
        {
            var context = Context(new(0, 0, 600, 500));
            var anchor = new Point(200, 100);
            var drawings = Flatten(Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, kind, anchor, 1))).ToArray();
            var geometries = drawings.OfType<GeometryDrawing>().ToArray();
            var plate = Assert.IsType<RectangleGeometry>(geometries[0].Geometry);
            Assert.Equal(new Rect(0, 0, 228, 84), plate.Rect);
            Assert.Equal(8, plate.RadiusX);
            Assert.Equal(AgentCardLayout.PlugSockets[(int)kind].Color, Assert.IsType<SolidColorBrush>(geometries[0].Pen!.Brush).Color);
            Assert.Equal(new Point(), Assert.IsType<EllipseGeometry>(geometries[1].Geometry).Center);
            Assert.Equal(dashed, geometries.Any(drawing => drawing.Pen?.DashStyle == DashStyles.Dash));
            Assert.Equal(iconCount, geometries.Count(drawing => drawing.Geometry is PathGeometry or StreamGeometry));
            var label = string.Concat(drawings.OfType<GlyphRunDrawing>().SelectMany(drawing => drawing.GlyphRun.Characters));
            if (kind == AgentPlugKind.KnowledgeBrain) Assert.Contains("Knowledge Brain — Modul folgt", label);

            var desktop = Guid.NewGuid();
            var card = AgentPlugStateTests.Card(desktop, -500, -500) with { AgentPlugs = new(true) };
            var controller = AgentPlugStateTests.Controller(new([card]), desktop);
            Assert.Equal(default, controller.HitPlugTarget(new(0, new(205, 105), CanvasPointerButton.Left,
                CanvasModifiers.None, context.View), 0, (_, _) => AgentPlugAnimationSample.Settled(true)));
        });

    [Fact]
    public void OffscreenCardStillPaintsItsVisibleCableAndNodeBeforeCardChrome()
        => WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var offscreen = AgentPlugStateTests.Card(desktop, -600, 100);
            var onscreen = AgentPlugStateTests.Card(desktop, 350, 160) with { AgentPlugs = new(true) };
            var pose = Pose(AgentPlugKind.Context, offscreen.Bounds, new(130, 140));
            var context = Context(new(0, 0, 600, 500));
            var layer = new MissionCardLayer(() => [new(offscreen), new(onscreen)], _ => null, _ => null);
            var frame = context.Frame with { AgentCables = [pose] };
            var drawing = Draw(dc =>
            {
                dc.PushClip(new RectangleGeometry(new Rect(context.Size)));
                layer.Draw(dc, context with { Frame = frame });
                dc.Pop();
            });
            Assert.True(drawing.Bounds.Left >= 0);
            var items = Flatten(drawing).OfType<GeometryDrawing>().ToList();
            int cable = items.FindIndex(d => d.Pen is { Thickness: 7 });
            int node = items.FindIndex(d => d.Geometry is RectangleGeometry { Rect.Width: 228 });
            int gear = items.FindIndex(d => d.Geometry is RectangleGeometry
                { Rect.Width: AgentCardLayout.PlugGearSize - 1, RadiusX: 6 });
            Assert.True(cable >= 0 && cable < node && node < gear);

            var culled = Pose(AgentPlugKind.Context, offscreen.Bounds, new(-400, 300));
            var hidden = Draw(dc => layer.Draw(dc, context with { Frame = frame with { AgentCables = [culled] } }));
            Assert.DoesNotContain(Flatten(hidden).OfType<GeometryDrawing>(), d => d.Pen is { Thickness: 7 });
        });

    [Fact]
    public void ZoomingOutScalesPlugNodeAndItsTextProportionally()
        => WorkspaceViewTests.OnSta(() =>
        {
            var card = new CanvasRect(0, 0, 320, 180);
            var pose = Pose(AgentPlugKind.Role, card, new(400, 100));
            var viewport = new Rect(0, 0, 1000, 800);
            var fullView = new CanvasViewTransform(0, 0, 1.0, new(0, 0, 1000, 800));
            var zoomedOutView = new CanvasViewTransform(0, 0, 0.5, new(0, 0, 1000, 800));

            Assert.True(AgentPlugNodeLayout.TryProject(pose, fullView, viewport, out var fullNode));
            Assert.True(AgentPlugNodeLayout.TryProject(pose, zoomedOutView, viewport, out var zoomedNode));
            Assert.Equal(228, fullNode.Node.Width);
            Assert.Equal(114, zoomedNode.Node.Width);
            Assert.Equal(42, zoomedNode.Node.Height);
            Assert.Equal(fullNode.Tray.Width * 0.5, zoomedNode.Tray.Width);

            var context = Context(new(0, 0, 1000, 800));
            var fullDrawing = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, AgentPlugKind.Role,
                fullNode.Anchor, 1, scale: fullNode.Scale));
            var zoomedDrawing = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, AgentPlugKind.Role,
                zoomedNode.Anchor, 1, scale: zoomedNode.Scale));

            Assert.Equal(fullDrawing.Bounds.Width * 0.5, zoomedDrawing.Bounds.Width, 3);
            Assert.Equal(fullDrawing.Bounds.Height * 0.5, zoomedDrawing.Bounds.Height, 3);
        });

    private static AgentCablePose Pose(AgentPlugKind kind, CanvasRect card, CanvasPoint end, double trim = 1)
    {
        var physics = new AgentCablePhysics();
        physics.Reset(AgentCardLayout.SocketWorldAnchor(card, kind), end, 0);
        return new(new(Guid.NewGuid(), kind), card, new(physics.CurrentCurve), trim, 1, 1, true, false, null);
    }

    private static OverviewAnnotationContext Context(System.Drawing.Rectangle screen, double dpi = 1) =>
        new(OverviewAnnotationSnapshot.Create([], 0, 0, 1, screen, null, false),
            new(0, 0, 1, new(screen.X, screen.Y, screen.Width, screen.Height), dpi, dpi),
            new(dpi, dpi), new(screen.Width / dpi, screen.Height / dpi));

    private static DrawingGroup Draw(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        return visual.Drawing;
    }

    private static IEnumerable<Drawing> Flatten(Drawing item) =>
        item is DrawingGroup group ? group.Children.SelectMany(Flatten) : [item];
}
