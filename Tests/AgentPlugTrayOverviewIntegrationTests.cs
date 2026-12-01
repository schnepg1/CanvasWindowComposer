using System.Drawing;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Threading;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.Tests.AgentCableOverviewIntegrationTests;
using static CanvasDesktop.Tests.AgentPlugDockingDocumentTests;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentPlugTrayOverviewIntegrationTests
{
    [Fact]
    [Trait("Category", "NativeRendering")]
    public void SocketClickUnfoldsAndOccupiedGripMovesWithoutCoveringTheOwner()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost(reduceMotion: true);
            var doc = host.Document;
            var view = View(host.Overview, host.Pass);
            var origin = view.LocalToWorld(view.DipToLocal(new CanvasPoint(340, 125)));
            double scale = view.DpiX / view.Zoom;
            var owner = AgentPlugStateTests.Card(host.Desktop, origin.X, origin.Y, 260 * scale, 160 * scale)
                with { AgentPlugs = new(true) };
            var note = Note(host.Desktop);
            Assert.True(doc.ApplyBatch(0, host.Desktop, [owner, note]));
            var card = AgentCardLayout.FromDip(view.WorldToDip(owner.Bounds));
            const AgentPlugKind kind = AgentPlugKind.Rules;
            var socket = card.SocketCenter(AgentCardLayout.PlugSockets[(int)kind], 1);
            MouseEventArgs At(double x, double y) => AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(x, y)));
            AgentCablePose Pose() => Assert.Single(Frame(host.Pass).AgentCables);
            AgentPlugSlotState Slot() => Assert.Single(doc.Items.Single(item => item.Id == owner.Id).AgentPlugs!.Slots!.Value);

            long revision = doc.Revision;
            host.Click(At(socket.X, socket.Y));
            Assert.Equal(revision + 1, doc.Revision);
            var opened = AgentPlugNodeLayout.For(Pose(), view);
            Assert.True(opened.PaintBounds.Right < card.Card.Left);
            Assert.Equal(opened.Node.Right, opened.Connection.X);
            Assert.Equal(opened.Connection, AgentCableRenderer.ProjectDistance(Pose(), view, Pose().VisibleLength));

            var controller = AgentPlugStateTests.Controller(doc, host.Desktop);
            Assert.True(controller.TryDockTextCard(new(owner.Id, kind), note));
            var original = Slot();
            revision = doc.Revision;
            host.Click(At(socket.X, socket.Y));
            Assert.Equal(revision, doc.Revision);

            double gripX = opened.Grip.Left + opened.Grip.Width / 2;
            double gripY = opened.Grip.Top + opened.Grip.Height / 2;
            var grip = At(gripX, gripY);
            var insideOwner = At(card.Card.Left + 25, gripY + 45);
            host.Down(grip);
            Assert.True(host.Pass.Capture);
            host.Move(insideOwner);
            var preview = Pose();
            Assert.True(preview.ShowNode);
            Assert.Equal(revision, doc.Revision);
            var unconstrained = new AgentPlugNodeLayout(AgentCableRenderer.Project(view, preview.Path.Curve.End), view.Zoom);
            Assert.True(unconstrained.Node.IntersectsWith(card.Card));
            var safePreview = AgentPlugNodeLayout.For(preview, view);
            Assert.False(safePreview.PaintBounds.IntersectsWith(card.Card));

            host.Up(insideOwner);
            Assert.False(host.Pass.Capture);
            Assert.Equal(revision + 1, doc.Revision);
            var moved = Slot();
            Assert.True(moved.Deployed);
            Assert.NotEqual(original.RelativeOffset, moved.RelativeOffset);
            Assert.Equal(note.Id, moved.DockedTextCardId);
            Assert.True(doc.IsDocked(note.Id));
            var placed = AgentPlugNodeLayout.For(Pose(), view);
            Assert.Equal(safePreview.Anchor.X, placed.Anchor.X, 6);
            Assert.Equal(safePreview.Anchor.Y, placed.Anchor.Y, 6);
            Assert.True(doc.Undo(host.Desktop));
            Assert.Equal(original, Slot());

            host.Down(At(socket.X, socket.Y));
            var body = At(card.Card.Left + 70, card.Card.Top + 85);
            host.Move(body);
            host.Up(body);
            Assert.False(Slot().Deployed);
            Assert.Equal(note.Id, Slot().DockedTextCardId);
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void AnimatedTrayEntersRangeOfStationaryDragAndReleasesTheTimerAfterDrop()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var view = View(host.Overview, host.Pass);
            CanvasPoint World(double x, double y) => view.LocalToWorld(view.DipToLocal(new CanvasPoint(x, y)));
            var scale = view.DpiX / view.Zoom;
            var origin = World(55, 65);
            var anchor = World(370, 130);
            var note = Note(host.Desktop) with { A = World(65, 350), B = World(170, 398) };
            var owner = AgentPlugStateTests.Card(host.Desktop, origin.X, origin.Y, 220 * scale, 140 * scale) with
            {
                AgentPlugs = new(false, [new(AgentPlugKind.Rules, true, new(anchor.X - origin.X, anchor.Y - origin.Y))])
            };
            var doc = host.Document;
            doc.ApplyBatch(0, host.Desktop, [owner, note]);
            Assert.True(doc.Update(owner with { AgentPlugs = owner.AgentPlugs! with { Expanded = true } }));

            host.Clock.Advance(225);
            Tick(host.Overview);
            var moving = Assert.Single(Frame(host.Pass).AgentCables);
            Assert.True(moving.Animated);
            var atRest = AgentPlugNodeLayout.For(moving with { Trim = 1 }, view).Tray;
            var point = new System.Windows.Point(atRest.Right + 18, atRest.Top + 15);
            var early = AgentPlugNodeLayout.For(moving, view).Tray;
            Assert.True(point.X - early.Right > AgentTrayDropZone.Proximity);
            var press = AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(115, 366)));
            var release = AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(point.X, point.Y)));
            host.Down(press);
            Assert.True(host.Pass.Capture);
            host.Move(release);
            Assert.Null(Frame(host.Pass).AgentTrayHighlight);

            host.Clock.Advance(150);
            Tick(host.Overview);
            Assert.True(host.Pass.Capture);
            Assert.Equal(new AgentCableKey(owner.Id, AgentPlugKind.Rules), Frame(host.Pass).AgentTrayHighlight);
            var timer = Field<DispatcherTimer>(host.Overview, "_annotationAnimationTimer");
            Assert.True(timer.IsEnabled);

            long revision = doc.Revision;
            host.Up(release);
            Assert.Equal(revision + 1, doc.Revision);
            Assert.True(doc.IsDocked(note.Id));
            Assert.False(host.Pass.Capture);
            Assert.Null(Frame(host.Pass).AgentTrayHighlight);
            for (int i = 0; i < 40 && timer.IsEnabled; i++)
            {
                host.Clock.Advance(40);
                Tick(host.Overview);
            }
            Assert.False(timer.IsEnabled);
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void CapturedSelectionDocksAcrossMixedDpiAndRoutesExclusiveReleases() =>
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var doc = host.Document;
            var pass = host.Pass;
            var passes = Field<List<OverviewOverlay>>(host.Overview, "_passes");
            var secondBounds = new Rectangle(pass.OriginX - 900, pass.OriginY, 900, 720);
            using var second = new OverviewOverlay(ScreenWithBounds(pass.Screen, secondBounds), useSharedAnnotationClock: true)
                { Bounds = secondBounds };
            second.SetDrawingLayers(Field<IReadOnlyList<IOverviewAnnotationLayer>>(host.Overview, "_drawingLayers"));
            second.Show();
            passes.Insert(0, second);
            try
            {
                SetDpi(pass.Handle, pass.Bounds, 96);
                SetDpi(second.Handle, secondBounds, 144);
                var startView = View(host.Overview, pass);
                var endView = View(host.Overview, second);
                Assert.Equal(1.5, endView.DpiX);
                Assert.True(second.OriginX < 0);

                var origin = startView.LocalToWorld(new(185, 110));
                var target = endView.LocalToWorld(new(250, 220));
                var owner = AgentPlugStateTests.Card(host.Desktop, origin.X, origin.Y, 360 / startView.Zoom, 205 / startView.Zoom)
                    with { AgentPlugs = new(true, [new(AgentPlugKind.Rules, true, new(target.X - origin.X, target.Y - origin.Y))]) };
                var firstOrigin = startView.LocalToWorld(new(90, 420));
                var secondOrigin = startView.LocalToWorld(new(325, 440));
                var first = Note(host.Desktop, firstOrigin.X, firstOrigin.Y);
                var other = Note(host.Desktop, secondOrigin.X, secondOrigin.Y);
                doc.ApplyBatch(0, host.Desktop, [owner, first, other]);
                var secondarySource = (HwndSource)System.Windows.PresentationSource.FromVisual(second.AnnotationSurface!)!;
                SetDpi(secondarySource.Handle, secondBounds, 144);
                pass.Activate();
                var key = new AgentCableKey(owner.Id, AgentPlugKind.Rules);
                var controller = AgentPlugStateTests.Controller(doc, host.Desktop);
                AgentCablePose Pose() => Assert.Single(Frame(second).AgentCables);
                var tray = AgentPlugNodeLayout.For(Pose(), endView).Tray;
                var dip = new CanvasPoint(tray.Left + 34, tray.Top + 12);
                var releaseOnSecond = endView.DipToLocal(dip);
                var release = AgentPlugTrayTestHost.At(new(releaseOnSecond.X + second.OriginX - pass.OriginX, releaseOnSecond.Y));
                var nearOnSecond = endView.DipToLocal(new CanvasPoint(tray.Left - 10, dip.Y));
                var near = AgentPlugTrayTestHost.At(new(nearOnSecond.X + second.OriginX - pass.OriginX, nearOnSecond.Y));
                var downFirst = AgentPlugTrayTestHost.At(startView.WorldToLocal(new CanvasPoint(first.A.X + 18, first.A.Y + 18)));
                var downOther = AgentPlugTrayTestHost.At(startView.WorldToLocal(new CanvasPoint(other.A.X + 18, other.A.Y + 18)));
                var onBody = AgentPlugTrayTestHost.At(startView.WorldToLocal(new CanvasPoint(origin.X + 140, origin.Y + 120)));
                int prompts = 0;
                host.Overview.PromptConfirmationDialog = (_, _, prompt) => { prompts++; return (false, prompt); };

                void Drag(MouseEventArgs down)
                {
                    host.Down(down);
                    Assert.True(pass.Capture);
                    host.Move(release);
                    Assert.False(second.Capture);
                }
                Drag(downFirst);
                Assert.Equal(key, Frame(second).AgentTrayHighlight);
                Assert.Null(Frame(pass).AgentTrayHighlight);
                host.Overview.HandleEscape();
                Assert.False(pass.Capture);
                Assert.Null(Frame(second).AgentTrayHighlight);
                Assert.False(doc.IsDocked(first.Id));

                host.Overview.Selection.Replace([new(CanvasItemKind.Annotation, first.Id), new(CanvasItemKind.Annotation, other.Id)]);
                Drag(downFirst);
                Assert.Null(Frame(second).AgentTrayHighlight);
                host.Overview.HandleEscape();
                host.Overview.Selection.Clear();

                host.Down(downFirst);
                Assert.True(pass.Capture);
                host.Move(near);
                Assert.Equal(key, Frame(second).AgentTrayHighlight);
                host.Move(release);
                Assert.Equal(key, Frame(second).AgentTrayHighlight);
                var before = doc.Revision;
                host.Up(release);
                Assert.Equal(before + 1, doc.Revision);
                Assert.True(doc.IsDocked(first.Id));
                Assert.Equal(first, Frame(second).DockedNotes[key]);
                Assert.False(pass.Capture);
                Assert.Null(Frame(second).AgentTrayHighlight);
                Assert.DoesNotContain(host.Overview.SelectionItems(), i => i.Key.Id == first.Id);
                Assert.False(host.Overview.CollectNoteInInventory(first.Id));

                Drag(downOther);
                before = doc.Revision;
                Assert.Null(Frame(second).AgentTrayHighlight);
                host.Up(release);
                Assert.Equal(before, doc.Revision);
                Assert.Equal(other, doc.Items.Single(item => item.Id == other.Id));
                Assert.Equal(0, prompts);

                Assert.True(doc.Undo(host.Desktop));
                Drag(downFirst);
                Assert.Equal(key, Frame(second).AgentTrayHighlight);
                Assert.True(controller.TryDockTextCard(key, other));
                before = doc.Revision;
                Assert.Null(Frame(second).AgentTrayHighlight);
                host.Up(release);
                Assert.Equal(before, doc.Revision);
                Assert.Equal(0, prompts);
                Assert.False(doc.IsDocked(first.Id));
                host.Down(downFirst);
                host.Move(onBody);
                host.Up(onBody);
                Assert.Equal(1, prompts);
                Assert.Equal(before, doc.Revision);

                var marked = doc.Items.Single(item => item.Id == owner.Id);
                Assert.True(doc.Update(marked with { AgentPlugs = marked.AgentPlugs! with { Expanded = false } }));
                host.Clock.Advance(90);
                Tick(host.Overview);
                Assert.InRange(Pose().Trim, 0.01, 0.99);
                Assert.Equal(other, Frame(second).DockedNotes[key]);
                Assert.True(doc.IsDocked(other.Id));
                Assert.True(doc.Undo(host.Desktop));
                host.Clock.Advance(400);
                Tick(host.Overview);
                Assert.Equal(1, Pose().Trim);
                Assert.True(doc.Update(marked with { B = new(marked.B.X, marked.A.Y + 60) }));
                host.Clock.Advance(120);
                Tick(host.Overview);
                Assert.Equal(0.5, Pose().Trim);
                Assert.Equal(other, Frame(second).DockedNotes[key]);
                Assert.True(doc.Undo(host.Desktop));
                host.Clock.Advance(400);
                Tick(host.Overview);

                var eject = AgentPlugNodeLayout.For(Pose(), endView).Eject;
                var ejectClick = AgentPlugTrayTestHost.At(endView.DipToLocal(new CanvasPoint(eject.Left + 10, eject.Top + 10)));
                // Invoke the same pointer entry point on the deterministic destination pass.
                pass.OnMouseButtonDown!(second, ejectClick);
                pass.OnMouseButtonUp!(second, ejectClick);
                var twice = new MouseEventArgs(MouseButtons.Left, 2, ejectClick.X, ejectClick.Y, 0);
                pass.OnMouseButtonDown!(second, twice);
                pass.OnMouseDoubleClicked!(second, twice);
                Application.DoEvents();
                Assert.False(doc.IsDocked(other.Id));
                Assert.Null(host.Overview.AnnotationEditor);
                Assert.NotEqual(other.Bounds, doc.Items.Single(item => item.Id == other.Id).Bounds);
                Assert.True(doc.Undo(host.Desktop));
                Assert.Equal(other, doc.Items.Single(item => item.Id == other.Id));
                Assert.True(doc.IsDocked(other.Id));
                Assert.Null(Frame(second).AgentTrayHighlight);
            }
            finally { passes.Remove(second); }
        });
}

internal sealed class AgentPlugTrayTestHost : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("canvas-tray-overview-");
    private readonly WindowManager _windows;

    public Guid Desktop { get; } = Guid.NewGuid();
    public FakeClock Clock { get; } = new(1000);
    public OverviewManager Overview { get; }
    public OverviewOverlay Pass { get; }
    public AnnotationDocument Document => Overview.Annotations!;

    public AgentPlugTrayTestHost(bool reduceMotion = false)
    {
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        var input = new FakeInputRouter();
        var config = new FakeAppConfig { EnableStartupIntro = false, DesktopPanMomentum = false, ReduceStartupMotion = reduceMotion };
        _windows = new(canvas, api, config, input, Clock);
        Overview = new(canvas, _windows, api, input, config, gestureClock: Clock,
            dwm: new FakeDwmThumbnailApi(), prefersReducedStartupMotion: () => false, isSpaceHeld: () => false);
        Overview.HerdrSessions = new MockAgentSessionManager();
        Overview.AttachAnnotations(new FakeVirtualDesktops { CurrentDesktopId = Desktop },
            Path.Combine(_folder.FullName, "annotations.json"));
        Overview.TransitionTo(OverviewMode.Zooming);
        Pass = Field<List<OverviewOverlay>>(Overview, "_passes").Single(surface => surface.Screen.Primary);
    }

    public static MouseEventArgs At(CanvasPoint point) =>
        new(MouseButtons.Left, 1, (int)Math.Round(point.X), (int)Math.Round(point.Y), 0);

    public void Down(MouseEventArgs e) => SendPrimaryMouse(Pass, 0x201, e);
    public void Up(MouseEventArgs e) => SendPrimaryMouse(Pass, 0x202, e);
    public void Move(MouseEventArgs e) => SendPrimaryMouse(Pass, 0x200, e);

    public void Click(MouseEventArgs e)
    {
        Down(e);
        Up(e);
        Application.DoEvents();
    }

    public void Dispose()
    {
        Overview.Dispose();
        _windows.Dispose();
        _folder.Delete(recursive: true);
    }
}
