using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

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
        {
            Assert.Equal(zone, AgentTrayDropClassifier.Classify(new(90, 60), Rect.Empty, [zone], _ => false, _ => default).Zone);
            Assert.Equal(AgentTrayDropKind.Canvas, AgentTrayDropClassifier.Classify(new(90, 40), zone.Tray,
                [zone], _ => false, _ => default).Kind);
        }
        Assert.Equal(AgentTrayDropKind.Blocked, AgentTrayDropClassifier.Classify(new(90, 60), Rect.Empty,
            [occupied], _ => true, _ => default).Kind);
    }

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
