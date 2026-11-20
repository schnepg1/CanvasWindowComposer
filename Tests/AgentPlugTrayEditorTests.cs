using System.Drawing;
using System.Windows.Forms;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.Tests.AgentCableOverviewIntegrationTests;
using static CanvasDesktop.Tests.AgentPlugDockingDocumentTests;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentPlugTrayEditorTests
{
    [Fact]
    public void EjectPublishesLinkBoundsAndConnectorChangesInOneHistoryStep()
    {
        var note = Note(Guid.NewGuid()) with { A = new(125, 78), B = new(20, 30) };
        var slot = new AgentPlugSlotState(AgentPlugKind.Rules, true, new(335, 30), note.Id);
        var owner = Owner(note.DesktopId, slot);
        var old = AnnotationGeometry.ComputePortAnchors(note.Bounds, ConnectionPort.Right, owner.Bounds, ConnectionPort.Left);
        var arrow = new CanvasAnnotation(Guid.NewGuid(), note.DesktopId, AnnotationKind.Arrow, old.A, old.B,
            SourceId: note.Id, SourcePort: ConnectionPort.Right, TargetId: owner.Id, TargetPort: ConnectionPort.Left);
        var doc = new AnnotationDocument([owner, note, arrow]);
        var controller = AgentPlugStateTests.Controller(doc, note.DesktopId);
        var key = new AgentCableKey(owner.Id, slot.Kind);
        var origin = new CanvasPoint(600, 400);
        var moved = note.Translate(580, 370);
        var anchors = AnnotationGeometry.ComputePortAnchors(moved.Bounds, arrow.SourcePort, owner.Bounds, arrow.TargetPort);
        var released = arrow with { A = anchors.A, B = anchors.B };
        int changes = 0;
        doc.Changed += () =>
        {
            changes++;
            Assert.Equal(doc.IsDocked(note.Id) ? arrow : released, doc.Items[2]);
        };
        Assert.False(controller.TryEjectDockedTextCard(key, Guid.NewGuid(), origin));
        Assert.True(controller.TryEjectDockedTextCard(key, note.Id, origin));
        Assert.Equal(1, changes);
        Assert.Equal(moved, doc.Items[1]);
        Assert.True(doc.Undo(note.DesktopId));
        Assert.Equal(new[] { owner, note, arrow }, doc.Items);
        Assert.True(doc.Undo(note.DesktopId, redo: true));
        Assert.Equal(moved, doc.Items[1]);
    }

    [Fact]
    public void EjectPrefersVisibleNeighborAndFallsBackAtWorldLimits()
    {
        var note = Note(Guid.NewGuid());
        var layout = new AgentPlugNodeLayout(new(500, 80));
        var view = new CanvasViewTransform(0, 0, 1, new(-800, 0, 900, 600), 1, 1);
        var right = view.LocalToWorld(new(740, 80));
        var left = view.LocalToWorld(new(383, 80));
        Assert.Equal(right, OverviewManager.EjectedNoteOrigin(note, layout, view, new(-800, 0, 900, 600)));
        Assert.Equal(left, OverviewManager.EjectedNoteOrigin(note, layout, view, new(-800, 0, 780, 600)));
        Assert.Equal(right, OverviewManager.EjectedNoteOrigin(note, layout, view, Rectangle.Empty));
        var distant = new CanvasViewTransform(20_000_000, 0, 1, view.Monitor, 1, 1);
        Assert.Equal(note.A, OverviewManager.EjectedNoteOrigin(note, layout, distant, Rectangle.Empty));
    }

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void TrayEditorOpensOnExposedTextAndTracksPartialAndFullOcclusion() =>
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var view = View(host.Overview, host.Pass);
            CanvasPoint World(double x, double y) => view.LocalToWorld(view.DipToLocal(new CanvasPoint(x, y)));
            CanvasAnnotation CardAt(double x, double y, double width, double height)
            {
                var a = World(x, y);
                var b = World(x + width, y + height);
                return AgentPlugStateTests.Card(host.Desktop, a.X, a.Y, b.X - a.X, b.Y - a.Y);
            }

            var doc = host.Document;
            var note = Note(host.Desktop);
            var agent = CardAt(60, 105, 285, 150);
            var target = World(400, 160);
            var owner = agent with { AgentPlugs = new(true, [new(AgentPlugKind.Role, true,
                new(target.X - agent.A.X, target.Y - agent.A.Y), note.Id)]) };
            doc.ApplyBatch(0, host.Desktop, [owner, note]);

            var tray = new AgentPlugNodeLayout(AgentCableRenderer.VisibleEnd(Assert.Single(Frame(host.Pass).AgentCables), view)).Tray;
            // Bodies cover the old center and edge samples, leaving the upper-left text exposed.
            var lower = CardAt(tray.Left - 10, tray.Top + 10, tray.Width + 20, 80);
            var middle = CardAt(tray.Left + 75, tray.Top - 35, 55, 45);
            Assert.True(doc.ApplyBatch(doc.Revision, host.Desktop, [lower, middle]));
            var click = AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(tray.Left + 34, tray.Top + 5)));
            host.Click(click);
            var editor = Assert.IsType<AnnotationTextEditor>(host.Overview.AnnotationEditor);
            Assert.Equal(note.Id, editor.CurrentItem.Id);
            Assert.Equal(note.Id, Frame(host.Pass).EditingDockedNote);

            // The initial click can become obscured while another part of the text area stays visible.
            var coverClick = CardAt(tray.Left - 2, tray.Top - 3, 60, 24);
            doc.Put(coverClick);
            Assert.Same(editor, host.Overview.AnnotationEditor);
            editor.Editor.Text = "Discard this draft when the tray is covered";

            var coverTray = CardAt(tray.Left - 6, tray.Top - 5, tray.Width + 12, tray.Height + 20);
            doc.Put(coverTray);
            Assert.Null(host.Overview.AnnotationEditor);
            Assert.Null(Frame(host.Pass).EditingDockedNote);
            Assert.Equal(note, doc.Items.Single(item => item.Id == note.Id));

            doc.Delete(host.Desktop, coverTray.Id);
            doc.Delete(host.Desktop, coverClick.Id);
            host.Down(click);
            doc.Put(coverClick);
            host.Up(click);
            Application.DoEvents();
            Assert.Null(host.Overview.AnnotationEditor);
            Assert.True(doc.IsDocked(note.Id));
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void TrayClickReusesEditorAndPreservesOriginalThroughCancelSaveAndInvalidation() =>
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var doc = host.Document;
            var note = Note(host.Desktop, 30, 80);
            var view = View(host.Overview, host.Pass);
            var ownerOrigin = view.LocalToWorld(new(80, 110));
            var target = view.LocalToWorld(view.DipToLocal(new CanvasPoint(430, 165)));
            var owner = AgentPlugStateTests.Card(host.Desktop, ownerOrigin.X, ownerOrigin.Y,
                305 / view.Zoom, 200 / view.Zoom) with
            {
                AgentPlugs = new(true, [new(AgentPlugKind.Role, true,
                    new(target.X - ownerOrigin.X, target.Y - ownerOrigin.Y), note.Id)])
            };
            var arrow = new CanvasAnnotation(Guid.NewGuid(), host.Desktop, AnnotationKind.Arrow, note.A, owner.B,
                SourceId: note.Id, TargetId: owner.Id);
            doc.ApplyBatch(0, host.Desktop, [owner, note, arrow]);
            var key = new AgentCableKey(owner.Id, AgentPlugKind.Role);
            CanvasAnnotation CurrentOwner() => doc.Items.Single(item => item.Id == owner.Id);
            var layout = new AgentPlugNodeLayout(AgentCableRenderer.VisibleEnd(Assert.Single(Frame(host.Pass).AgentCables), view));
            var click = AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(layout.Tray.Left + 40, layout.Tray.Top + 12)));
            AnnotationTextEditor Open()
            {
                host.Click(click);
                var editor = Assert.IsType<AnnotationTextEditor>(host.Overview.AnnotationEditor);
                Assert.Equal(note.Id, editor.CurrentItem.Id);
                Assert.DoesNotContain(host.Overview.Selection.Ids, item => item.Id == note.Id);
                Assert.Equal(note.Id, Frame(host.Pass).EditingDockedNote);
                return editor;
            }

            var edit = Open();
            var anchor = view.DipToLocal(new CanvasPoint(layout.Tray.X, layout.Tray.Y));
            double expected = (host.Pass.OriginX + anchor.X) / System.Windows.Media.VisualTreeHelper.GetDpi(edit).DpiScaleX;
            Assert.InRange(edit.Left, expected - 2, expected + 2);
            var twice = new MouseEventArgs(MouseButtons.Left, 2, click.X, click.Y, 0);
            host.Pass.OnMouseButtonDown!(host.Pass, twice);
            host.Pass.OnMouseDoubleClicked!(host.Pass, twice);
            Application.DoEvents();
            Assert.Same(edit, host.Overview.AnnotationEditor);
            edit.Editor.Text = "Discard this draft";
            host.Overview.HandleEscape();
            Assert.Equal(note, doc.Items[1]);
            Assert.Null(host.Overview.AnnotationEditor);

            edit = Open();
            edit.Editor.Text = "Saved";
            edit.Stroke = 5;
            Assert.True(edit.Complete(true));
            var edited = doc.Items[1];
            Assert.Equal("Saved", edited.Text);
            Assert.Equal(5, edited.Stroke);
            Assert.Equal(note.A, edited.A);
            Assert.True(doc.IsDocked(note.Id));
            Assert.Equal(arrow, doc.Items[2]);

            edit = Open();
            edit.Editor.Text = "This write is stale";
            var current = CurrentOwner();
            doc.Update(current with { AgentPlugs = current.AgentPlugs! with { Expanded = false } });
            Assert.Null(host.Overview.AnnotationEditor);
            Assert.False(edit.Complete(true));
            Assert.Equal(edited, doc.Items[1]);
            Assert.True(doc.Undo(host.Desktop));
            host.Clock.Advance(400);
            Tick(host.Overview);

            edit = Open();
            edit.Editor.Text = "";
            Assert.True(edit.Complete(true));
            Assert.Null(CurrentOwner().AgentPlugs!.Slots!.Value[0].DockedTextCardId);
            Assert.Single(doc.Items);
            Assert.True(doc.Undo(host.Desktop));
            Assert.Equal(edited, doc.Items.Single(item => item.Id == note.Id));
            Assert.Contains(arrow, doc.Items);
            Assert.True(doc.IsDocked(note.Id));
            Assert.Contains(key, Frame(host.Pass).DockedNotes.Keys);
        });
}
