using System.Text.Json;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentPlugDockingDocumentTests
{
    internal static CanvasAnnotation Note(Guid desktop, double x = 20, double y = 30) =>
        new(Guid.NewGuid(), desktop, AnnotationKind.Text, new(x, y), new(x + 105, y + 48), Text: "Instructions");

    internal static CanvasAnnotation Owner(Guid desktop, params AgentPlugSlotState[] slots) =>
        AgentPlugStateTests.Card(desktop) with { AgentPlugs = new(true, [.. slots]) };

    [Fact]
    public void EditPublishesDockingAndConnectorVisibilityTogether()
    {
        var note = Note(Guid.NewGuid());
        var slot = new AgentPlugSlotState(AgentPlugKind.Role, true, new(500, 0));
        var owner = Owner(note.DesktopId, slot);
        var arrow = new CanvasAnnotation(Guid.NewGuid(), note.DesktopId, AnnotationKind.Arrow,
            note.B, owner.A, SourceId: note.Id, TargetId: owner.Id);
        var doc = new AnnotationDocument([owner, note, arrow]);
        var tool = new AnnotationCanvasTool(doc, () => note.DesktopId);
        tool.Select(note.Id);
        Assert.Equal(note, tool.Selected);
        List<bool> observed = [];
        doc.Changed += () =>
        {
            observed.Add(doc.IsDocked(note.Id));
            tool.PruneDockedSelection();
            Assert.Equal(doc.IsDocked(note.Id), doc.IsHiddenByPlugDocking(arrow));
        };
        var controller = AgentPlugStateTests.Controller(doc, note.DesktopId);
        var key = new AgentCableKey(owner.Id, slot.Kind);

        Assert.True(controller.TryDockTextCard(key, note));
        Assert.False(controller.TryDockTextCard(key, note));
        Assert.Null(tool.SelectedId);
        tool.Select(arrow.Id);
        Assert.Null(tool.SelectedId);
        tool.SetStyle("#FFFFFF", 4, [note.Id, arrow.Id]);
        var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 800, 600), 1, 1);
        Assert.Null(tool.Hit(new(0, note.A, CanvasPointerButton.Left, CanvasModifiers.None, view)));
        Assert.Equal(1, doc.Revision);
        Assert.Equal(note, doc.Items[1]);
        Assert.Equal(arrow, doc.Items[2]);
        Assert.True(doc.Undo(note.DesktopId));
        Assert.True(doc.Undo(note.DesktopId, redo: true));
        Assert.Equal(new[] { true, false, true }, observed);
    }

    [Fact]
    public void AllWritePathsRejectInvalidRelationsAtomically()
    {
        var note = Note(Guid.NewGuid());
        var owner = Owner(note.DesktopId, new AgentPlugSlotState(AgentPlugKind.Context, true, new(400, 0), note.Id));
        var doc = new AnnotationDocument([owner, note]);
        var other = Owner(note.DesktopId, new AgentPlugSlotState(AgentPlugKind.Role, true, new(400, 0), note.Id));
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([owner]));
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([owner, note, other]));
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([owner, note with { DesktopId = Guid.NewGuid() }]));
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([owner, note with { AgentTaskId = "agent" }]));
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([owner, note with { Kind = AnnotationKind.Rectangle }]));
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([Owner(note.DesktopId,
            new AgentPlugSlotState(AgentPlugKind.KnowledgeBrain, true, new(400, 0), note.Id)), note]));

        Assert.Throws<ArgumentException>(() => doc.Put(other));
        Assert.Throws<ArgumentException>(() => doc.Update(note with { InInventory = true }));
        Assert.Throws<ArgumentException>(() => doc.ApplyBatch(0, note.DesktopId, [other]));
        Assert.Throws<ArgumentException>(() => doc.ApplyDerivedChange(note.DesktopId, [note with { InBackground = true }]));
        Assert.Throws<ArgumentException>(() => doc.ApplyDerivedChange(note.DesktopId, [other], addMissing: true));
        Assert.Equal(0, doc.Revision);
        Assert.False(doc.Undo(note.DesktopId));
        Assert.Equal(new[] { owner, note }, doc.Items);
        Assert.True(doc.IsDocked(note.Id));
    }

    [Fact]
    public void VersionOneRepairsLinksInOwnerThenKindOrderAndPreservesSlotFields()
    {
        var note = Note(Guid.NewGuid());
        var foreign = Note(Guid.NewGuid());
        var background = Note(note.DesktopId) with { InBackground = true };
        var invalid = new AgentPlugSlotState(AgentPlugKind.KnowledgeBrain, true, new(1, 2), note.Id,
            new(4, 5), 64, "brain");
        var role = invalid with { Kind = AgentPlugKind.Role };
        var rules = invalid with { Kind = AgentPlugKind.Rules };
        var owner = Owner(note.DesktopId, rules, invalid, role, role with { Kind = AgentPlugKind.Context, DockedTextCardId = foreign.Id });
        var later = Owner(note.DesktopId, rules, invalid with { Kind = AgentPlugKind.Role, DockedTextCardId = background.Id },
            invalid with { Kind = AgentPlugKind.Context, DockedTextCardId = Guid.Empty },
            invalid with { DockedTextCardId = Guid.NewGuid() });
        var folder = Directory.CreateTempSubdirectory("canvas-tray-graph-");
        try
        {
            var path = Path.Combine(folder.FullName, "annotations.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new AnnotationPersistence.FileDocument
                { Items = [owner, later, note, foreign, background] }));
            var store = new AnnotationPersistence(path);
            Assert.Null(store.Status);
            Assert.True(store.Document.IsDocked(note.Id));
            var slots = store.Document.Items[0].AgentPlugs!.Slots!.Value;
            Assert.Equal(role, slots[2]);
            Assert.Equal(rules with { DockedTextCardId = null }, slots[0]);
            Assert.Equal(invalid with { DockedTextCardId = null }, slots[1]);
            Assert.Null(slots[3].DockedTextCardId);
            Assert.All(store.Document.Items[1].AgentPlugs!.Slots!.Value, slot => Assert.Null(slot.DockedTextCardId));
            Assert.Equal(new[] { note, foreign, background }, store.Document.Items.Skip(2));
            Assert.True(store.Save());
            Assert.Equal(store.Document.Items, new AnnotationPersistence(path).Document.Items);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DeletionAndUndoMaintainLinksWithEitherArrowPolicy(bool deleteNote, bool withConnectors)
    {
        var note = Note(Guid.NewGuid());
        var owner = Owner(note.DesktopId, new AgentPlugSlotState(AgentPlugKind.Rules, false, new(0, 0), note.Id));
        var arrow = new CanvasAnnotation(Guid.NewGuid(), note.DesktopId, AnnotationKind.Arrow,
            note.B, owner.A, SourceId: note.Id, TargetId: owner.Id);
        var doc = new AnnotationDocument([owner, note, arrow]);
        var id = deleteNote ? note.Id : owner.Id;
        if (withConnectors) Assert.True(doc.DeleteWithConnectors(note.DesktopId, [id]));
        else doc.Delete(note.DesktopId, id);

        Assert.False(doc.IsDocked(note.Id));
        Assert.Equal(!withConnectors, doc.Items.Contains(arrow));
        if (deleteNote) Assert.Null(doc.Items[0].AgentPlugs!.Slots!.Value[0].DockedTextCardId);
        else Assert.Contains(note, doc.Items);
        Assert.True(doc.Undo(note.DesktopId));
        Assert.True(doc.IsDocked(note.Id));
        Assert.Equal(new[] { owner, note, arrow }, doc.Items);
        Assert.True(doc.Undo(note.DesktopId, redo: true));
        Assert.False(doc.IsDocked(note.Id));
    }
}
