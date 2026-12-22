using CanvasDesktop;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class BackgroundZoneMoveTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "canvas-bg-zone-move-" + Guid.NewGuid().ToString("N"));
    private readonly string _annotations;
    private string _backgrounds => Path.Combine(_directory, "backgrounds.json");

    public BackgroundZoneMoveTests()
    {
        Directory.CreateDirectory(_directory);
        _annotations = Path.Combine(_directory, "annotations.json");
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void DraggingProjectAreaMovesAttachedBackgroundToNewBoundsAndPersistsTheLink()
        => WorkspaceViewTests.OnSta(() =>
        {
            var zone = new WorkspaceZone { Name = "Area", Bounds = new WorldRect { X = 100, Y = 100, W = 1000, H = 800 } };
            var config = new FakeAppConfig { EnableStartupIntro = false };
            using var rig = new WorkspaceHarness(new WorkspaceDocument { Zones = [zone] }, config: config);
            rig.Workspace.Start();
            using var overview = new OverviewManager(rig.Canvas, rig.Wm, rig.Api, rig.Input, config);
            overview.AttachZones(rig.Workspace.Zones);
            overview.AttachPlaceholderWorkspace(rig.Workspace);
            overview.AttachAnnotations(rig.Desktops, _annotations);
            var service = new BackgroundService(new BackgroundPersistence(_backgrounds),
                () => rig.Desktops.CurrentDesktopId, desktop => rig.Workspace.Zones.ItemsFor(desktop));
            rig.Workspace.Zones.Changed += service.ReconcileZones;
            var surface = new BackgroundSurface(Guid.NewGuid(), rig.Desktops.CurrentDesktopId, "Study", "builtin:study",
                new WorldRect { W = 1000, H = 800 }) { ZoneId = zone.Id };
            Assert.True(service.Add(surface));
            var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 1920, 1080));
            var label = ZoneLabelLayout.Get(zone.Bounds, view);
            Assert.NotNull(label);
            var start = new CanvasPoint(label!.Value.X + 5, label.Value.Y + 5);
            var tool = overview.SelectionTool!;
            Assert.True(tool.PointerDown(new(0, start, CanvasPointerButton.Left, CanvasModifiers.None, view)));
            tool.PointerMove(new(0, new(start.X + 300, start.Y + 50), CanvasPointerButton.Left, CanvasModifiers.None, view));
            tool.PointerUp(new(0, new(start.X + 300, start.Y + 50), CanvasPointerButton.Left, CanvasModifiers.None, view));
            Assert.Equal(400, rig.Workspace.Zones.Items.Single().Bounds.X);
            Assert.Equal(150, rig.Workspace.Zones.Items.Single().Bounds.Y);
            var moved = Assert.Single(service.Items);
            Assert.Equal(400, moved.Bounds.X);
            Assert.Equal(150, moved.Bounds.Y);
            Assert.Equal(surface.ZoneId, moved.ZoneId);
            var persisted = Assert.Single(new BackgroundPersistence(_backgrounds).Items);
            Assert.Equal(400, persisted.Bounds.X);
            Assert.Equal(150, persisted.Bounds.Y);
            Assert.Equal(surface.ZoneId, persisted.ZoneId);
        });
}
