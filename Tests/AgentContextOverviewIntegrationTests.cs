using System.Drawing;
using System.Windows.Forms;
using CanvasDesktop.CanvasView;
using Windows.Win32;
using Windows.Win32.Foundation;
using static CanvasDesktop.Tests.AgentCableOverviewIntegrationTests;
using static CanvasDesktop.Tests.AgentPlugTrayTestHost;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentContextOverviewIntegrationTests
{
    [Fact]
    [Trait("Category", "NativeRendering")]
    public void MagnifierCapturesAcrossMonitorsAndEnterFreezesOneUndoableSnapshot() =>
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var pass = host.Pass;
            var passes = Field<List<OverviewOverlay>>(host.Overview, "_passes");
            var bounds = new Rectangle(pass.OriginX - 900, pass.OriginY, 900, 720);
            using var second = new OverviewOverlay(ScreenWithBounds(pass.Screen, bounds), useSharedAnnotationClock: true)
                { Bounds = bounds };
            second.SetDrawingLayers(Field<IReadOnlyList<IOverviewAnnotationLayer>>(host.Overview, "_drawingLayers"));
            second.Show();
            passes.Insert(0, second);
            try
            {
                SetDpi(pass.Handle, pass.Bounds, 96);
                SetDpi(second.Handle, bounds, 144);
                var firstView = View(host.Overview, pass);
                var secondView = View(host.Overview, second);
                Assert.Equal(1.5, secondView.DpiX);
                Assert.True(second.OriginX < 0);
                pass.Activate();

                var owner = AddContextCard(host, out var docked);
                var target = secondView.LocalToWorld(new(250, 245));
                var free = AgentPlugDockingDocumentTests.Note(host.Desktop, target.X + 10, target.Y) with { Text = "Frozen note", InBackground = true };
                host.Document.Put(free);
                var search = Header(host, owner.Id, AgentContextHeader.Search);
                host.Click(search);
                var draft = Assert.IsType<AgentContextRadiusSession>(Session(host));
                Assert.Equal(600, draft.Radius);
                Assert.NotNull(Frame(pass).AgentContextPanel);
                Assert.Null(Frame(second).AgentContextPanel);
                Assert.Empty(Frame(pass).AgentContextCircles);
                Assert.Contains("tray note", Frame(pass).AgentContextMessage);
                Assert.True(host.Overview.CanvasInputSuspended);
                Assert.False(host.Overview.UnifiedDock!.IsDockVisible);
                Assert.False(pass.ZoomControls?.Visible ?? false);

                SendPrimaryMouse(pass, 0x203, search);
                host.Up(search);
                Assert.Same(draft, Session(host));
                Assert.False(pass.Capture);

                var center = draft.Center;
                var localCenter = firstView.WorldToLocal(center);
                var handle = At(new(localCenter.X + 4, localCenter.Y + 2));
                var grab = firstView.LocalToWorld(new(handle.X, handle.Y));
                var release = At(new(250 + second.OriginX - pass.OriginX, 245 + second.OriginY - pass.OriginY));
                host.Down(handle);
                Assert.True(pass.Capture);
                host.Move(release);
                Assert.True(pass.Capture);
                Assert.False(second.Capture);
                var expected = new CanvasPoint(target.X + center.X - grab.X, target.Y + center.Y - grab.Y);
                Assert.Equal(expected.X, draft.Center.X, 8);
                Assert.Equal(expected.Y, draft.Center.Y, 8);
                var offscreen = passes.Where(surface => surface.Visible).Min(surface => surface.Screen.Bounds.Left) - pass.OriginX - 10;
                host.Move(At(new(offscreen, 245)));
                Assert.Equal(expected.X, draft.Center.X, 8);
                host.Up(release);
                Assert.False(pass.Capture);
                Assert.Equal(draft.Center, Frame(second).AgentContextDraft?.Center);
                var camera = host.Overview.ViewCamera;
                double zoom = camera.Zoom, cameraX = camera.X, cameraY = camera.Y;
                pass.OnWheel!(pass, release.X, release.Y, 60, false, true, false, false);
                pass.OnWheel!(pass, release.X, release.Y, 120, true, false, false, false);
                pass.OnGestureZoom!(pass, search.X, search.Y, -3);
                Key(pass, Keys.Up);
                Key(pass, Keys.Down);
                Key(pass, Keys.Control | Keys.N);
                Key(pass, Keys.OemMinus);
                Assert.Equal(600 * Math.Sqrt(1.1), draft.Radius, 8);
                Assert.Equal((zoom, cameraX, cameraY), (camera.Zoom, camera.X, camera.Y));
                Assert.False(Field<ZoneCanvasTool>(host.Overview, "_zoneTool").Gesture.Armed);
                Assert.False(pass.AnnotationSurface!.HasAnimatedFrameContent);
                Assert.False(second.AnnotationSurface!.HasAnimatedFrameContent);

                long before = host.Document.Revision;
                var enter = new KeyEventArgs(Keys.Enter);
                pass.OnKey!(pass, enter);
                pass.OnKey(pass, new KeyEventArgs(Keys.Enter));
                pass.OnKeyReleased!(pass, new KeyEventArgs(Keys.Enter));
                Application.DoEvents();
                Assert.True(enter.SuppressKeyPress);
                Assert.Null(Session(host));
                Assert.False(host.Overview.CanvasInputSuspended);
                Assert.True(host.Overview.UnifiedDock.IsDockVisible);
                Assert.Equal(before + 1, host.Document.Revision);
                var saved = Slot(host, owner.Id);
                Assert.Equal(draft.Center, saved.ContextCenter);
                Assert.Equal(draft.Radius, saved.ContextRadius);
                Assert.Equal(docked.Id, saved.DockedTextCardId);
                var frozen = Assert.IsType<AgentContextSnapshot>(saved.FrozenContext);
                Assert.Equal(free.Text, Assert.Single(frozen.Notes).Text);

                Assert.True(host.Document.Undo(host.Desktop));
                Assert.Null(Slot(host, owner.Id).FrozenContext);
                Assert.True(host.Document.Undo(host.Desktop, redo: true));
                Assert.Equal(saved, Slot(host, owner.Id));
                Assert.True(host.Document.Update(free with { Text = "Source edited after capture" }));
                Assert.True(host.Document.Update(Owner(host, owner.Id).Translate(10, 12)));
                Assert.Equal(saved, Slot(host, owner.Id));
                var path = Field<string>(Field<AnnotationPersistence>(host.Overview, "_annotationStore"), "_path");
                var restored = new AnnotationPersistence(path).Document.Items.Single(item => item.Id == owner.Id);
                Assert.Equal(saved, Assert.Single(restored.AgentPlugs!.Slots!.Value));

                pass.OnWheel(pass, search.X, search.Y, -120, false, true, false, false);
                Assert.True(host.Overview.ViewCamera.Zoom < zoom || host.Overview.IsZoomSettling);
            }
            finally { passes.Remove(second); }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void PanelButtonsAndLifecycleDiscardDraftsAndReleaseCapture() =>
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var pass = host.Pass;
            var owner = AddContextCard(host, out _);
            var search = Header(host, owner.Id, AgentContextHeader.Search);
            host.Click(search);
            var panel = Assert.IsType<AgentContextPanelLayout>(Frame(pass).AgentContextPanel);
            var confirm = AtDip(host, panel.Confirm);
            var cancel = AtDip(host, panel.Cancel);
            long before = host.Document.Revision;
            host.Down(confirm);
            Assert.True(pass.Capture);
            host.Up(cancel);
            Assert.NotNull(Session(host));
            Assert.Equal(before, host.Document.Revision);
            host.Click(confirm);
            Assert.Equal(before + 1, host.Document.Revision);
            Assert.Null(Session(host));
            var saved = Slot(host, owner.Id);

            host.Click(search);
            Assert.Equal(saved.ContextCenter, Session(host)!.Center);
            Assert.Equal(saved.ContextRadius, Session(host)!.Radius);
            Key(pass, Keys.Up);
            host.Click(cancel);
            Assert.Null(Session(host));
            host.Click(search);
            Key(pass, Keys.Down);
            Key(pass, Keys.Escape);
            Assert.Null(Session(host));
            host.Click(search);
            host.Overview.HandleEscape();
            Assert.Null(Session(host));
            Assert.Equal(before + 1, host.Document.Revision);
            Assert.Equal(saved, Slot(host, owner.Id));

            host.Click(search);
            var canvas = At(new(250, 360));
            host.Down(canvas);
            Assert.True(pass.Capture);
            pass.Capture = false;
            host.Up(canvas);
            Assert.Null(Session(host));
            Assert.Equal(saved, Slot(host, owner.Id));
            Assert.Equal(before + 1, host.Document.Revision);

            host.Click(search);
            var input = Field<FakeInputRouter>(host.Overview, "_input");
            using (var other = new Form())
            {
                other.Show();
                input.RaiseWindowFocused(other.Handle);
                Assert.Null(Session(host));
            }
            pass.Activate();
            host.Click(search);
            host.Down(canvas);
            Assert.True(pass.Capture);
            var current = Owner(host, owner.Id);
            Assert.True(host.Document.Update(current with { AgentPlugs = current.AgentPlugs! with { Expanded = false } }));
            Assert.Null(Session(host));
            Assert.False(pass.Capture);
            host.Up(canvas);
            Assert.Equal(saved, Slot(host, owner.Id));
            Assert.Equal(before + 2, host.Document.Revision);
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void EnterHeldBeforeOpeningCannotConfirmUntilPressedAgain() =>
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var owner = AddContextCard(host, out _);
            var pass = host.Pass;
            var search = Header(host, owner.Id, AgentContextHeader.Search);
            long before = host.Document.Revision;

            const uint keyDown = 0x0100, keyUp = 0x0101;
            const int previousKeyState = 1 << 30, enterScanCode = 0x1C;
            void SendEnter(uint message, int flags = 0) => PInvoke.SendMessage((HWND)pass.Handle,
                message, (WPARAM)(nuint)Keys.Enter, (LPARAM)(1 | (enterScanCode << 16) | flags));

            SendEnter(keyDown);
            host.Click(search);
            var draft = Assert.IsType<AgentContextRadiusSession>(Session(host));
            SendEnter(keyDown, previousKeyState);
            SendEnter(keyDown, previousKeyState);
            Assert.Same(draft, Session(host));
            Assert.Equal(before, host.Document.Revision);
            Assert.Null(Slot(host, owner.Id).FrozenContext);

            SendEnter(keyUp, previousKeyState | int.MinValue);
            Assert.Same(draft, Session(host));
            SendEnter(keyDown);
            Assert.Null(Session(host));
            Assert.Equal(before + 1, host.Document.Revision);
            Assert.NotNull(Slot(host, owner.Id).FrozenContext);
            SendEnter(keyUp, previousKeyState | int.MinValue);
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void SizeErrorKeepsTheDraftAndHeldEnterDoesNotRetryIt() =>
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var owner = AddContextCard(host, out _);
            var overflow = new AgentContextSnapshot(1, host.Desktop, DateTimeOffset.UtcNow, new(0, 0), 600,
                [new(Guid.NewGuid(), new string('x', 16 * 1024 * 1024), new(0, 0, 120, 120))], [], [], []);
            var extra = AgentPlugStateTests.Card(host.Desktop, 200_000, 200_000, 340, 150) with
            {
                AgentPlugs = new(false, [new(AgentPlugKind.Context, false, default, ContextCenter: new(0, 0),
                    ContextRadius: 600, FrozenContext: overflow)])
            };
            host.Document.Put(extra);
            var pass = host.Pass;
            host.Click(Header(host, owner.Id, AgentContextHeader.Search));
            var session = Assert.IsType<AgentContextRadiusSession>(Session(host));
            var before = host.Document.Revision;
            pass.OnKey!(pass, new KeyEventArgs(Keys.Enter));
            Field<OverviewFrameScheduler>(host.Overview, "_visualFrames").Flush();
            Assert.Same(session, Session(host));
            Assert.Contains("16 MiB", Frame(pass).AgentContextMessage);
            Assert.Equal(before, host.Document.Revision);
            Assert.Null(Slot(host, owner.Id).FrozenContext);

            Assert.True(host.Document.Update(extra with { AgentPlugs = null }));
            pass.OnKey(pass, new KeyEventArgs(Keys.Enter));
            Assert.Equal(before + 1, host.Document.Revision);
            Assert.Same(session, Session(host));
            pass.OnKeyReleased!(pass, new KeyEventArgs(Keys.Enter));
            Key(pass, Keys.Enter);
            Assert.Equal(before + 2, host.Document.Revision);
            Assert.Null(Session(host));
            Assert.NotNull(Slot(host, owner.Id).FrozenContext);
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void PassiveCirclesFollowHoverAndExpandedVisibleNodesAndHideForOcclusionPillsAndLod() =>
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var owner = AddContextCard(host, out _);
            var search = Header(host, owner.Id, AgentContextHeader.Search);
            var pinboard = Header(host, owner.Id, AgentContextHeader.Pinboard);
            Assert.Empty(Frame(host.Pass).AgentContextCircles);
            MoveAndFlush(host, pinboard);
            var preview = Assert.Single(Frame(host.Pass).AgentContextCircles);
            Assert.True(preview.Highlighted);
            Assert.Equal(600, preview.Radius);
            host.Click(pinboard);
            Assert.Null(Session(host));
            MoveAndFlush(host, At(new(80, 340)));
            Assert.Empty(Frame(host.Pass).AgentContextCircles);

            var saved = Slot(host, owner.Id) with { ContextRadius = 9900 };
            var expanded = owner with { AgentPlugs = new(true, [saved]) };
            Assert.True(host.Document.Update(expanded));
            var circle = Assert.Single(Frame(host.Pass).AgentContextCircles);
            Assert.Equal(8000, circle.Radius);
            Assert.False(circle.Highlighted);
            Assert.False(host.Pass.AnnotationSurface!.HasAnimatedFrameContent);
            MoveAndFlush(host, search);
            Assert.True(Assert.Single(Frame(host.Pass).AgentContextCircles).Highlighted);

            var view = View(host.Overview, host.Pass);
            var pose = Frame(host.Pass).AgentCables.Single(p => p.Key.CardId == owner.Id);
            var anchor = new AgentPlugNodeLayout(AgentCableRenderer.VisibleEnd(pose, view)).Anchor;
            var points = view.LocalToWorld(view.DipToLocal(new CanvasPoint(anchor.X - 5, anchor.Y - 5)));
            double scale = view.DpiX / view.Zoom;
            var occluder = AgentPlugStateTests.Card(host.Desktop, points.X, points.Y, 260 * scale, 155 * scale);
            host.Document.Put(occluder);
            Assert.Empty(Frame(host.Pass).AgentContextCircles);
            Assert.Null(Frame(host.Pass).AgentContextHover);
            Assert.True(host.Document.Undo(host.Desktop));

            Assert.True(host.Document.Update(expanded with { AgentPlugs = expanded.AgentPlugs! with { Expanded = false } }));
            Assert.Empty(Frame(host.Pass).AgentContextCircles);
            Assert.True(host.Document.Update(expanded with { B = new(expanded.B.X, expanded.A.Y + 60) }));
            Assert.Empty(Frame(host.Pass).AgentContextCircles);
            Assert.True(host.Document.Update(expanded with { B = new(expanded.A.X + 95 * scale, expanded.A.Y + 95 * scale) }));
            Assert.Empty(Frame(host.Pass).AgentContextCircles);
            Assert.Equal(9900, Slot(host, owner.Id).ContextRadius);
        });

    private static CanvasAnnotation AddContextCard(AgentPlugTrayTestHost host, out CanvasAnnotation docked)
    {
        var view = View(host.Overview, host.Pass);
        var origin = view.LocalToWorld(view.DipToLocal(new CanvasPoint(35, 75)));
        var anchor = view.LocalToWorld(view.DipToLocal(new CanvasPoint(420, 155)));
        var scale = view.DpiX / view.Zoom;
        docked = AgentPlugDockingDocumentTests.Note(host.Desktop, anchor.X, anchor.Y);
        var owner = AgentPlugStateTests.Card(host.Desktop, origin.X, origin.Y, 300 * scale, 155 * scale) with
        {
            AgentPlugs = new(true, [new(AgentPlugKind.Context, true, new(anchor.X - origin.X, anchor.Y - origin.Y), docked.Id)])
        };
        host.Document.ApplyBatch(host.Document.Revision, host.Desktop, [owner, docked]);
        return owner;
    }

    private static AgentContextRadiusSession? Session(AgentPlugTrayTestHost host) =>
        Field<AgentContextRadiusSession?>(host.Overview, "_agentContextSession");

    private static CanvasAnnotation Owner(AgentPlugTrayTestHost host, Guid id) => host.Document.Items.Single(item => item.Id == id);

    private static AgentPlugSlotState Slot(AgentPlugTrayTestHost host, Guid id) =>
        Assert.Single(Owner(host, id).AgentPlugs!.Slots!.Value);

    private static MouseEventArgs Header(AgentPlugTrayTestHost host, Guid owner, AgentContextHeader header)
    {
        var view = View(host.Overview, host.Pass);
        var pose = Frame(host.Pass).AgentCables.Single(p => p.Key.CardId == owner);
        var node = new AgentPlugNodeLayout(AgentCableRenderer.VisibleEnd(pose, view));
        return AtDip(host, header == AgentContextHeader.Search ? node.Search : node.Pinboard);
    }

    private static MouseEventArgs AtDip(AgentPlugTrayTestHost host, System.Windows.Rect bounds) =>
        At(View(host.Overview, host.Pass).DipToLocal(new CanvasPoint(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)));

    private static void Key(OverviewOverlay pass, Keys keys)
    {
        pass.OnKey!(pass, new KeyEventArgs(keys));
        pass.OnKeyReleased!(pass, new KeyEventArgs(keys));
    }

    private static void MoveAndFlush(AgentPlugTrayTestHost host, MouseEventArgs point)
    {
        host.Pass.OnMouseMoved!(host.Pass, new(MouseButtons.None, 0, point.X, point.Y, 0));
        Field<OverviewFrameScheduler>(host.Overview, "_visualFrames").Flush();
    }
}
