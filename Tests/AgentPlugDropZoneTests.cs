using System.Windows;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.Tests.AgentCableOverviewIntegrationTests;
using static CanvasDesktop.Tests.AgentPlugDockingDocumentTests;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentPlugDropZoneTests
{
    private static AgentTrayDropZone Zone(Rect tray, bool active = true, Guid? note = null) =>
        new(new(Guid.NewGuid(), AgentPlugKind.Role), tray, tray, active, note);

    [Fact]
    public void ProximityUsesDipDistanceAndRequiresIntersectingDraggedBounds()
    {
        var tray = Zone(new(100, 100, 200, 30));
        var moved = new Rect(170, 62, 40, 18);
        AgentTrayDrop Pick(Point point, Rect note) =>
            AgentTrayDropClassifier.Classify(point, note, [tray], _ => false, _ => default);
        Assert.Equal(tray, Pick(new(190, 76), moved).Zone);
        Assert.Equal(AgentTrayDropKind.Canvas, Pick(new(190, 75.9), moved).Kind);
        Assert.Equal(AgentTrayDropKind.Canvas, Pick(new(190, 76), new(10, 10, 20, 20)).Kind);
        Assert.Equal(tray, Pick(new(180, 106), Rect.Empty).Zone);
    }

    [Fact]
    public void DrawOrderBreaksTiesAndHigherNodesAndCardChromeBlockTheTray()
    {
        var first = Zone(new(50, 50, 80, 30));
        var last = Zone(new(150, 50, 80, 30));
        var note = new Rect(110, 50, 60, 30);
        AgentTrayDrop Pick(Point p, params AgentTrayDropZone[] zones) =>
            AgentTrayDropClassifier.Classify(p, note, zones, _ => false, _ => default);
        Assert.Equal(last, Pick(new(140, 60), first, last).Zone);
        Assert.Equal(first, Pick(new(135, 60), first, last).Zone);
        Assert.Equal(last.Key, Pick(new(70, 60), first, last with { Tray = first.Tray, Node = first.Node }).Zone?.Key);
        Assert.Equal(AgentTrayDropKind.PassiveNode, Pick(new(70, 60), first, last with { Node = first.Node }).Kind);
        var card = Guid.NewGuid();
        Assert.Equal(card, AgentTrayDropClassifier.Classify(new(140, 60), note, [first, last],
            _ => false, _ => (false, card)).Body);
        Assert.Equal(AgentTrayDropKind.PassiveNode, AgentTrayDropClassifier.Classify(new(70, 60), note, [first],
            _ => false, _ => (true, null)).Kind);
        Assert.Equal(AgentTrayDropKind.Canvas, AgentTrayDropClassifier.Classify(new(140, 60), note, [first],
            point => point.X <= 130, _ => default).Kind);
    }

    [Fact]
    public void OccupiedAndRetractingTraysRetainDirectDropIntent()
    {
        var occupied = Zone(new(50, 50, 80, 30), note: Guid.NewGuid());
        var inactive = occupied with { Active = false, NoteId = null };
        foreach (var zone in new[] { occupied, inactive })
            Assert.Equal(zone, AgentTrayDropClassifier.Classify(new(90, 60), Rect.Empty, [zone], _ => false, _ => default).Zone);
        Assert.Equal(occupied, AgentTrayDropClassifier.Classify(new(90, 40), occupied.Tray,
            [occupied], _ => false, _ => default).Zone);
        Assert.Equal(AgentTrayDropKind.Canvas, AgentTrayDropClassifier.Classify(new(90, 40), inactive.Tray,
            [inactive], _ => false, _ => default).Kind);
        Assert.Equal(AgentTrayDropKind.Blocked, AgentTrayDropClassifier.Classify(new(90, 60), Rect.Empty,
            [occupied], _ => true, _ => default).Kind);
    }

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void OccupiedTrayConsumesNearDropThatWouldOtherwisePrompt()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var view = View(host.Overview, host.Pass);
            CanvasPoint World(double x, double y) => view.LocalToWorld(view.DipToLocal(new CanvasPoint(x, y)));
            var scale = view.DpiX / view.Zoom;
            var ownerOrigin = World(60, 100);
            var anchor = World(400, 160);
            var note = Note(host.Desktop);
            var owner = AgentPlugStateTests.Card(host.Desktop, ownerOrigin.X, ownerOrigin.Y, 280 * scale, 140 * scale) with
            {
                AgentPlugs = new(true, [new(AgentPlugKind.Rules, true,
                    new(anchor.X - ownerOrigin.X, anchor.Y - ownerOrigin.Y), note.Id)])
            };
            var promptOrigin = World(650, 210);
            var prompt = AgentPlugStateTests.Card(host.Desktop, promptOrigin.X, promptOrigin.Y, 180 * scale, 110 * scale);
            var start = World(60, 385);
            var end = World(165, 433);
            var dragged = Note(host.Desktop) with { A = start, B = end };
            var doc = host.Document;
            doc.ApplyBatch(0, host.Desktop, [owner, prompt, note, dragged]);
            var layout = new AgentPlugNodeLayout(AgentCableRenderer.VisibleEnd(Assert.Single(Frame(host.Pass).AgentCables), view));
            var press = AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(72, 402)));
            var dropDip = new Point(layout.Tray.Right + 20, layout.Tray.Top + 15);
            var release = AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(dropDip.X, dropDip.Y)));
            var pressWorld = view.LocalToWorld(new(press.X, press.Y));
            var releaseWorld = view.LocalToWorld(new(release.X, release.Y));
            var moved = dragged.Translate(releaseWorld.X - pressWorld.X, releaseWorld.Y - pressWorld.Y);
            Assert.False(layout.Node.Contains(dropDip));
            Assert.False(CanvasSelection.Contains(prompt.Bounds, releaseWorld));
            Assert.True(CanvasSelection.Contains(prompt.Bounds, CanvasSelection.Center(moved.Bounds)));
            int prompts = 0;
            int edits = 0;
            host.Overview.PromptConfirmationDialog = (_, _, text) => { prompts++; return (false, text); };
            doc.Changed += () => edits++;
            long revision = doc.Revision;

            host.Down(press);
            Assert.True(host.Pass.Capture);
            host.Move(release);
            Assert.Null(Frame(host.Pass).AgentTrayHighlight);
            host.Up(release);

            Assert.Equal(0, edits);
            Assert.Equal(0, prompts);
            Assert.Equal(revision, doc.Revision);
            Assert.Equal(dragged, doc.Items.Single(item => item.Id == dragged.Id));
            Assert.True(doc.IsDocked(note.Id));
            Assert.False(host.Pass.Capture);
        });

    [Fact]
    public void SelectionPreviewAndReleaseShareThresholdAndCancellation()
    {
        var item = AgentPlugDockingDocumentTests.Note(Guid.NewGuid());
        var key = new CanvasItemId(CanvasItemKind.Annotation, item.Id);
        var selection = new CanvasSelection();
        selection.SwitchDesktop(item.DesktopId);
        var tool = new CanvasSelectionTool(selection, () => [new(key, item.Bounds, Annotation: item)], _ => key, () => false);
        var view = new CanvasViewTransform(0, 0, 2, new(0, 0, 800, 600), 1.5, 1.5);
        var press = new CanvasPointer(0, new(60, 60), CanvasPointerButton.Left, CanvasModifiers.None, view);
        var release = press with { Position = new(64, 60) };
        List<CanvasSelectionMove> commits = [];
        tool.MoveRequested += commits.Add;
        Assert.True(tool.PointerDown(press));
        tool.PointerMove(press with { Position = new(63, 60) });
        Assert.Null(tool.MovePreview);
        tool.PointerMove(release);
        Assert.Equal(release.World, tool.MovePreview?.DropPoint);
        Assert.Equal(release, tool.MovePreview?.Pointer);
        tool.Cancel();
        tool.PointerUp(release);
        Assert.Empty(commits);
        Assert.Null(tool.MovePreview);
        Assert.True(tool.PointerDown(press));
        tool.PointerUp(release);
        Assert.Equal(release, Assert.Single(commits).Pointer);
        Assert.Null(tool.MovePreview);
    }
}
