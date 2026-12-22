using System;
using System.Linq;
using CanvasDesktop.CanvasView;
using CanvasDesktop.Overlays;
using Xunit;

namespace CanvasDesktop.Tests;

public class AnnotationConnectorReconcilerTests
{
    private static readonly Guid Desktop = Guid.NewGuid();

    [Fact]
    public void CleanupWaitsForWorkspaceAndPreservesEphemeralShapeWithoutUndo()
    {
        var arrow = new CanvasAnnotation(Guid.NewGuid(), Desktop, AnnotationKind.Arrow,
            new(10, 10), new(100, 100), SourceId: Guid.NewGuid(), SourcePort: ConnectionPort.Right, SourceEphemeral: true);
        var otherDesktop = arrow with { Id = Guid.NewGuid(), DesktopId = Guid.NewGuid() };
        var doc = new AnnotationDocument([arrow, otherDesktop]);
        int saves = 0;
        var reconciler = new AnnotationConnectorReconciler(doc, () => Desktop, () => [], () => saves++);
        reconciler.CleanOrphanedArrows(false);
        Assert.Equal(arrow, doc.Items.Single(a => a.Id == arrow.Id));
        Assert.Equal(0, saves);
        reconciler.CleanOrphanedArrows(true);
        var detached = doc.Items.Single(a => a.Id == arrow.Id);
        Assert.Null(detached.SourceId);
        Assert.Equal(ConnectionPort.Auto, detached.SourcePort);
        Assert.False(detached.SourceEphemeral);
        Assert.Equal(arrow.A, detached.A);
        Assert.Equal(arrow.B, detached.B);
        Assert.Equal(otherDesktop, doc.Items.Single(a => a.Id == otherDesktop.Id));
        Assert.False(doc.Undo(Desktop));
        Assert.Equal(1, saves);
    }

    [Fact]
    public void CleanupDeletesDurableMissingEndpointsAsUndoableEdit()
    {
        var arrow = new CanvasAnnotation(Guid.NewGuid(), Desktop, AnnotationKind.Arrow,
            new(10, 10), new(100, 100), TargetId: Guid.NewGuid());
        var doc = new AnnotationDocument([arrow]);
        int saves = 0;
        var reconciler = new AnnotationConnectorReconciler(doc, () => Desktop, () => [], () => saves++);
        reconciler.CleanOrphanedArrows(true);
        Assert.Empty(doc.Items);
        Assert.Equal(1, saves);
        Assert.True(doc.Undo(Desktop));
        Assert.Equal(arrow, Assert.Single(doc.Items));
    }

    [Fact]
    public void ReconcileIgnoresSynchronousReentryAndFoldsIntoPreviousUndo()
    {
        var note = new CanvasAnnotation(Guid.NewGuid(), Desktop, AnnotationKind.Text, new(100, 100), new(300, 200), Text: "Note");
        var arrow = new CanvasAnnotation(Guid.NewGuid(), Desktop, AnnotationKind.Arrow,
            new(300, 150), new(700, 150), SourceId: note.Id, SourcePort: ConnectionPort.Right);
        var doc = new AnnotationDocument([note, arrow]);
        int saves = 0, selectionReads = 0, changes = 0;
        var reconciler = new AnnotationConnectorReconciler(doc, () => Desktop, () =>
        {
            selectionReads++;
            var current = doc.Items.Single(a => a.Id == note.Id);
            return [new CanvasSelectionItem(new(CanvasItemKind.Annotation, note.Id), current.Bounds)];
        }, () => saves++);
        doc.Changed += () =>
        {
            changes++;
            if (doc.LastChange == AnnotationChangeKind.Edit) reconciler.ReconcileConnectedArrows();
        };
        doc.Put(note with { B = new(400, 200) });
        Assert.Equal(400, doc.Items.Single(a => a.Id == arrow.Id).A.X);
        Assert.Equal(2, changes);
        Assert.Equal(1, selectionReads);
        Assert.Equal(1, saves);
        Assert.True(doc.Undo(Desktop));
        Assert.Equal(note, doc.Items.Single(a => a.Id == note.Id));
        Assert.Equal(arrow, doc.Items.Single(a => a.Id == arrow.Id));
        Assert.False(doc.Undo(Desktop));
    }

    [Fact]
    public void CleanupPreservesDockedNoteMissingFromSelection()
    {
        var note = AgentPlugDockingDocumentTests.Note(Desktop);
        var owner = AgentPlugDockingDocumentTests.Owner(Desktop,
            new AgentPlugSlotState(AgentPlugKind.Role, true, new(400, 0), note.Id));
        var arrow = new CanvasAnnotation(Guid.NewGuid(), Desktop, AnnotationKind.Arrow,
            new(20, 30), new(500, 300), SourceId: note.Id);
        var doc = new AnnotationDocument([owner, note, arrow]);
        int saves = 0;
        var reconciler = new AnnotationConnectorReconciler(doc, () => Desktop, () => [], () => saves++);
        Assert.True(doc.IsDocked(note.Id));
        reconciler.CleanOrphanedArrows(true);
        Assert.Equal(arrow, doc.Items.Single(a => a.Id == arrow.Id));
        Assert.Equal(0, saves);
    }

    [Fact]
    public void ReconcileDoesNotMoveConnectorsHiddenByDocking()
    {
        var note = AgentPlugDockingDocumentTests.Note(Desktop);
        var owner = AgentPlugDockingDocumentTests.Owner(Desktop,
            new AgentPlugSlotState(AgentPlugKind.Role, true, new(400, 0), note.Id));
        var arrow = new CanvasAnnotation(Guid.NewGuid(), Desktop, AnnotationKind.Arrow,
            new(10, 10), new(500, 300), SourceId: note.Id, SourcePort: ConnectionPort.Right);
        var doc = new AnnotationDocument([owner, note, arrow]);
        int saves = 0;
        var reconciler = new AnnotationConnectorReconciler(doc, () => Desktop,
            () => [new CanvasSelectionItem(new(CanvasItemKind.Annotation, note.Id), new(100, 100, 200, 100))], () => saves++);
        Assert.True(doc.IsHiddenByPlugDocking(arrow));
        reconciler.ReconcileConnectedArrows();
        Assert.Equal(arrow, doc.Items.Single(a => a.Id == arrow.Id));
        Assert.Equal(0, saves);
    }

    [Fact]
    public void ReconcileDoesNotMoveWithinHalfUnitOrSave()
    {
        var id = Guid.NewGuid();
        var arrow = new CanvasAnnotation(Guid.NewGuid(), Desktop, AnnotationKind.Arrow,
            new(300.5, 150), new(700, 150), SourceId: id, SourcePort: ConnectionPort.Right);
        var doc = new AnnotationDocument([arrow]);
        int saves = 0;
        var reconciler = new AnnotationConnectorReconciler(doc, () => Desktop,
            () => [new CanvasSelectionItem(new(CanvasItemKind.Annotation, id), new(100, 100, 200, 100))], () => saves++);
        reconciler.ReconcileConnectedArrows();
        Assert.Equal(arrow, Assert.Single(doc.Items));
        Assert.Equal(0, saves);
    }
}

