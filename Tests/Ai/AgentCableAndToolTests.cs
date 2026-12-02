using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentCableAndToolTests
{
    [Fact]
    public void ThresholdUsesStartDpiAndClearsDragBeforeClassifyAndCommit()
    {
        var source = new AgentPlugDragSource(Guid.NewGuid(), Guid.NewGuid(), AgentPlugKind.Context, default, null);
        var controller = new CanvasToolController();
        AgentPlugCanvasTool? tool = null;
        int commits = 0;
        tool = new(_ => source, (_, pointer) =>
        {
            Assert.False(controller.Active);
            Assert.Null(tool!.Source);
            Assert.Null(tool.Preview);
            return new(AgentPlugDropKind.Canvas, pointer.World);
        }, (_, _) => commits++);
        var press = new CanvasPointer(0, new(150, 150), CanvasPointerButton.Left, CanvasModifiers.None,
            new(0, 0, 1, new(-800, 0, 800, 600), 1.5, 1.5));
        Assert.True(controller.TryBeginTool(press, tool));
        controller.MoveTool(press with { Position = new(155, 150) });
        Assert.Null(tool.Preview);
        var threshold = press with { Position = new(156, 150) };
        controller.MoveTool(threshold);
        Assert.Equal(threshold.World, tool.Preview!.Value.World);
        controller.CompleteTool(threshold with { Button = CanvasPointerButton.Right });
        controller.CompleteTool(threshold with { SurfaceId = 1 });
        Assert.True(controller.OwnsTool(tool));
        Assert.Equal(0, commits);
        controller.CompleteTool(threshold);
        Assert.Equal(1, commits);

        Assert.True(controller.TryBeginTool(press, tool));
        controller.CompleteTool(press);
        Assert.True(controller.TryBeginTool(press, tool));
        controller.MoveTool(threshold);
        controller.Cancel();
        Assert.Null(tool.Preview);
        Assert.Equal(1, commits);
    }

    [Fact]
    public void SocketClickAndTrayHandleDragHaveDistinctLifecycles()
    {
        var source = new AgentPlugDragSource(Guid.NewGuid(), Guid.NewGuid(), AgentPlugKind.Rules, default, null);
        var press = new CanvasPointer(0, new(150, 100), CanvasPointerButton.Left, CanvasModifiers.None,
            new(0, 0, 1, new(0, 0, 800, 600)));
        int clicks = 0;
        AgentPlugDragPreview? committed = null;
        var tool = new AgentPlugCanvasTool(_ => source, (_, pointer) => new(AgentPlugDropKind.Canvas, pointer.World),
            (preview, _) => committed = preview, (_, _) => clicks++);

        Assert.True(tool.PointerDown(press));
        tool.PointerUp(press with { Position = new(152, 100) });
        Assert.Equal(1, clicks);
        Assert.Null(committed);

        source = source with { TrayGrab = new(new(110, 75), new(40, 25)) };
        Assert.True(tool.PointerDown(press));
        tool.PointerUp(press);
        Assert.Null(committed);
        Assert.Equal(1, clicks);
        Assert.True(tool.PointerDown(press));
        var release = press with { Position = new(200, 135) };
        tool.PointerMove(release);
        Assert.Equal(new CanvasPoint(160, 110), tool.Preview!.Value.World);
        tool.Cancel();
        tool.PointerUp(release);
        Assert.Null(committed);
        Assert.True(tool.PointerDown(press));
        tool.PointerUp(release);
        Assert.Equal(new CanvasPoint(160, 110), committed!.Value.World);
        Assert.Equal(1, clicks);
        Assert.False(tool.HasPendingInteraction);
    }

    [Fact]
    public void SpawnRelocateReturnAndHistoryUseOneSlotAndPreserveItsFields()
    {
        var desktop = Guid.NewGuid();
        var card = AgentPlugStateTests.Card(desktop) with { AgentPlugs = new(true) };
        var note = AgentPlugDockingDocumentTests.Note(desktop);
        var doc = new AnnotationDocument([card, note]);
        var controller = AgentPlugStateTests.Controller(doc, desktop);
        AgentPlugDragSource Source() => controller.GetPlugDragSource(card.Id, AgentPlugKind.Context)!.Value;
        Assert.False(controller.TrySetPlugDeployment(Source(), null));
        Assert.True(controller.TrySetPlugDeployment(Source(), new(500, 200)));
        Assert.Equal(1, doc.Revision);
        var saved = Source().Slot! with { DockedTextCardId = note.Id, ContextCenter = new(20, 30), ContextRadius = 95 };
        var current = doc.Items[0];
        doc.Update(current with { AgentPlugs = new(true, [saved]) });
        var source = Source();
        Assert.True(controller.TrySetPlugDeployment(source, new(620, 90)));
        var moved = saved with { RelativeOffset = new(520, -10) };
        Assert.Equal(moved, Source().Slot);
        Assert.False(controller.TrySetPlugDeployment(source, null));
        Assert.False(controller.TrySetPlugDeployment(Source(), new(620, 90)));
        Assert.True(controller.TrySetPlugDeployment(Source(), null));
        Assert.Equal(moved with { Deployed = false }, Source().Slot);
        Assert.True(doc.Undo(desktop));
        Assert.Equal(moved, Source().Slot);
        Assert.True(doc.Undo(desktop));
        Assert.Equal(saved, Source().Slot);
        Assert.True(doc.Undo(desktop, redo: true));
        Assert.Equal(moved, Source().Slot);
        Assert.Single(doc.Items.Single(item => item.Id == card.Id).AgentPlugs!.Slots!.Value);
    }

    [Fact]
    public void ValidationAllowsUnrelatedEditsAndRejectsStaleSourcesAndInvalidAnchors()
    {
        var desktop = Guid.NewGuid();
        var card = AgentPlugStateTests.Card(desktop) with { AgentPlugs = new(true) };
        var doc = new AnnotationDocument([card]);
        var controller = AgentPlugStateTests.Controller(doc, desktop);
        AgentPlugDragSource Source() => controller.GetPlugDragSource(card.Id, AgentPlugKind.Role)!.Value;
        var start = Source();
        Assert.False(controller.TrySetPlugDeployment(start, new(double.NaN, 0)));
        Assert.False(controller.TrySetPlugDeployment(start, new(0, 10_000_001)));
        doc.Put(AgentPlugStateTests.Card(desktop));
        doc.Update(card with { Text = "Edited while dragging" });
        Assert.True(controller.TrySetPlugDeployment(start, new(-10_000_000, 10_000_000)));
        Assert.Equal("Edited while dragging", doc.Items.Single(i => i.Id == card.Id).Text);
        var beforeMove = Source();
        var moved = doc.Items.Single(i => i.Id == card.Id).Translate(30, 20);
        doc.Update(moved);
        Assert.False(controller.TrySetPlugDeployment(beforeMove, null));
        var beforeClose = Source();
        Assert.True(controller.SetPlugsExpanded(card.Id, false));
        Assert.False(controller.TrySetPlugDeployment(beforeClose, null));
        Assert.True(controller.SetPlugsExpanded(card.Id, true));
        var beforeInventory = Source();
        var current = doc.Items.Single(i => i.Id == card.Id);
        doc.Update(current with { InInventory = true });
        Assert.False(controller.TrySetPlugDeployment(beforeInventory, null));
    }

    [Fact]
    public void VersionOneRoundTripPreservesFifthPlugDeploymentAndLargeLegacyOffsets()
    {
        var folder = Directory.CreateTempSubdirectory("canvas-cable-state-");
        try
        {
            var path = Path.Combine(folder.FullName, "annotations.json");
            var storage = new AnnotationPersistence(path);
            var card = AgentPlugStateTests.Card(Guid.NewGuid()) with
            {
                AgentPlugs = new(true,
                [
                    new(AgentPlugKind.Role, true, new(1e200, -1e200)),
                    new(AgentPlugKind.KnowledgeBrain, false, default, SelectedBrainId: "project"),
                    new(AgentPlugKind.Rules, false, default),
                    new(AgentPlugKind.Skills, false, default, SelectedSkillIds: ["code-reviewer"])
                ])
            };
            storage.Document.Put(card);
            var controller = AgentPlugStateTests.Controller(storage.Document, card.DesktopId);
            var source = controller.GetPlugDragSource(card.Id, AgentPlugKind.Context)!.Value;
            Assert.True(controller.TrySetPlugDeployment(source, new(400, 520)));
            var updated = Assert.Single(storage.Document.Items);
            var expectedSlot = new AgentPlugSlotState(AgentPlugKind.Context, true, new(300, 420));
            Assert.Equal(card.AgentPlugs with { Slots = card.AgentPlugs.Slots!.Value.Add(expectedSlot) }, updated.AgentPlugs);
            Assert.True(storage.Save());
            Assert.Equal(updated, Assert.Single(new AnnotationPersistence(path).Document.Items));
            Assert.Equal(1, System.Text.Json.JsonSerializer.Deserialize<AnnotationPersistence.FileDocument>(File.ReadAllText(path))!.Version);
        }
        finally { folder.Delete(recursive: true); }
    }
}
