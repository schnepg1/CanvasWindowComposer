using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Threading;
using CanvasDesktop.CanvasView;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentCableOverviewIntegrationTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const uint LeftButtonDown = 0x201, LeftButtonUp = 0x202, MouseMove = 0x200;

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void CapturedDragDeploysAcrossMixedDpiAndReturnsWithoutKeepingTheClockAlive()
        => WorkspaceViewTests.OnSta(() =>
        {
            var folder = Directory.CreateTempSubdirectory("canvas-cable-overview-");
            try
            {
                var desktop = Guid.NewGuid();
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var clock = new FakeClock(1000);
                var config = new FakeAppConfig { EnableStartupIntro = false, DesktopPanMomentum = false };
                using var wm = new WindowManager(canvas, api, config, input, clock);
                using var overview = new OverviewManager(canvas, wm, api, input, config, gestureClock: clock,
                    dwm: new FakeDwmThumbnailApi(), prefersReducedStartupMotion: () => false, isSpaceHeld: () => false);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachAnnotations(new FakeVirtualDesktops { CurrentDesktopId = desktop }, Path.Combine(folder.FullName, "annotations.json"));
                overview.TransitionTo(OverviewMode.Zooming);
                var passes = Field<List<OverviewOverlay>>(overview, "_passes");
                var pass = passes.Single(surface => surface.Screen.Primary);
                var secondaryBounds = new Rectangle(pass.OriginX - 900, pass.OriginY, 900, 720);
                using var second = new OverviewOverlay(ScreenWithBounds(pass.Screen, secondaryBounds), useSharedAnnotationClock: true)
                {
                    Bounds = secondaryBounds
                };
                second.SetDrawingLayers(Field<IReadOnlyList<IOverviewAnnotationLayer>>(overview, "_drawingLayers"));
                second.Show();
                passes.Insert(0, second);
                try
                {
                    SetDpi(pass.Handle, pass.Bounds, 96);
                    SetDpi(second.Handle, secondaryBounds, 144);
                    var secondarySurface = second.AnnotationSurface!;
                    SetDpi(((HwndSource)System.Windows.PresentationSource.FromVisual(secondarySurface)!).Handle, secondaryBounds, 144);
                    Assert.Equal(96, pass.MonitorDpi);
                    Assert.Equal(144, second.MonitorDpi);
                    Assert.True(second.OriginX < 0);

                    var view = View(overview, pass);
                    var origin = view.LocalToWorld(new(185, 170));
                    var card = AgentPlugStateTests.Card(desktop, origin.X, origin.Y, 360 / view.Zoom, 210 / view.Zoom)
                        with { AgentPlugs = new(true) };
                    var secondView = View(overview, second);
                    var otherOrigin = secondView.LocalToWorld(new(140, 325));
                    var other = AgentPlugStateTests.Card(desktop, otherOrigin.X, otherOrigin.Y, 360 / view.Zoom, 200 / view.Zoom)
                        with { AgentPlugs = new(true) };
                    var document = overview.Annotations!;
                    document.Put(card);
                    document.Put(other);
                    CanvasAnnotation Current() => document.Items.Single(item => item.Id == card.Id);
                    AgentCablePose Cable() => Assert.Single(Frame(pass).AgentCables);
                    AgentPlugSlotState Slot() => Assert.Single(Current().AgentPlugs!.Slots!.Value);
                    var layout = AgentCardLayout.FromDip(view.WorldToDip(card.Bounds));
                    var contact = layout.SocketCenter(AgentCardLayout.PlugSockets[(int)AgentPlugKind.Rules], 1);
                    var press = At(view.DipToLocal(new(contact.X, contact.Y)));
                    var controller = Field<CanvasToolController>(overview, "_tools");
                    var tool = Field<AgentPlugCanvasTool>(overview, "_agentPlugTool");

                    void Down(MouseEventArgs e) => SendPrimaryMouse(pass, LeftButtonDown, e);
                    void Move(MouseEventArgs e) => SendPrimaryMouse(pass, MouseMove, e);
                    void Up(MouseEventArgs e) => SendPrimaryMouse(pass, LeftButtonUp, e);
                    void CheckDrag()
                    {
                        Assert.True(pass.Capture);
                        Assert.False(second.Capture);
                        Assert.True(controller.OwnsTool(tool));
                    }

                    long revision = document.Revision;
                    var target = At(new(-300, 240));
                    Down(press);
                    CheckDrag();
                    var seam = At(new(0, target.Y));
                    Assert.Equal(second.Screen.Bounds.Right, pass.OriginX);
                    Move(seam);
                    CheckDrag();
                    Assert.Equal(view.LocalToWorld(new(seam.X, seam.Y)), Cable().Path.Curve.End);
                    Assert.Equal(revision, document.Revision);
                    Move(target);
                    var preview = Cable();
                    Assert.False(preview.ShowNode);
                    Assert.Same(Frame(pass).AgentCables, Frame(second).AgentCables);
                    Assert.Equal(view.LocalToWorld(new(target.X, target.Y)), preview.Path.Curve.End);
                    typeof(Control).GetMethod("OnMouseLeave", PrivateInstance)!.Invoke(pass, [EventArgs.Empty]);
                    PInvoke.SendMessage((HWND)pass.Handle, 0x205, default, default); // WM_RBUTTONUP
                    CheckDrag();
                    pass.OnWheel!(pass, target.X, target.Y, -120, false, false, false);
                    CheckDrag();
                    Up(target);
                    Assert.False(pass.Capture);
                    Assert.False(controller.Active);
                    Assert.Equal(revision + 1, document.Revision);
                    var offset = Slot().RelativeOffset;
                    Assert.True(Slot().Deployed);
                    Assert.True(Cable().ShowNode);
                    Assert.Equal(new(Cable().Path.Curve.End.X - card.Bounds.X, Cable().Path.Curve.End.Y - card.Bounds.Y), offset);
                    Assert.Equal(preview.Path.Curve.End, Cable().Path.Curve.End);

                    var outside = At(new(0, passes.Min(p => p.Screen.Bounds.Top) - pass.OriginY - 24));
                    Assert.DoesNotContain(passes, p => p.Screen.Bounds.Contains(pass.OriginX + outside.X, pass.OriginY + outside.Y));
                    Down(press);
                    Move(outside);
                    CheckDrag();
                    Up(outside);
                    Assert.False(pass.Capture);
                    Assert.False(controller.Active);
                    Assert.Equal(revision + 1, document.Revision);
                    Assert.Equal(offset, Slot().RelativeOffset);

                    // A captured release can hit a different socket at the destination DPI.
                    Down(press);
                    var otherLayout = AgentCardLayout.FromDip(secondView.WorldToDip(other.Bounds));
                    var role = otherLayout.SocketCenter(AgentCardLayout.PlugSockets[0], 1);
                    var otherLocal = secondView.DipToLocal(new(role.X, role.Y - 5));
                    var otherRelease = At(new(otherLocal.X + second.OriginX - pass.OriginX, otherLocal.Y));
                    Move(otherRelease);
                    Up(otherRelease);
                    Assert.Equal(revision + 1, document.Revision);
                    Assert.Equal(offset, Slot().RelativeOffset);

                    // The seam belongs to the primary pass. Its preview cutout must reject that exact pixel.
                    pass.SetTaskbarPreviews([new(pass.OriginX, pass.OriginY + 80, 145, 65)]);
                    pass.SetTaskbarVisible(true);
                    var clippedRelease = At(new(0, 110));
                    Assert.True(pass.IsOutsideTaskbarRegion(pass.OriginX + clippedRelease.X, pass.OriginY + clippedRelease.Y));
                    Down(press);
                    Move(clippedRelease);
                    Up(clippedRelease);
                    Assert.Equal(revision + 1, document.Revision);
                    Assert.Equal(offset, Slot().RelativeOffset);
                    pass.SetTaskbarVisible(false);
                    pass.SetTaskbarPreviews([]);

                    // Escape, actual capture loss and loss of focus restore the deployed pose.
                    foreach (Action cancel in new Action[]
                    {
                        overview.HandleEscape,
                        () => pass.Capture = false,
                        () => typeof(Form).GetMethod("OnDeactivate", PrivateInstance)!.Invoke(pass, [EventArgs.Empty])
                    })
                    {
                        Down(press);
                        Move(At(new(-320, 210)));
                        Assert.False(Cable().ShowNode);
                        cancel();
                        Assert.False(controller.Active);
                        Assert.False(pass.Capture);
                        Assert.True(Cable().ShowNode);
                        Assert.Equal(revision + 1, document.Revision);
                    }

                    // Moving the full card moves both anchors before the document commit.
                    var body = At(new(385, 295));
                    var movedBody = At(new(430, 325));
                    var beforeMove = Cable();
                    Down(body);
                    Move(movedBody);
                    var moved = Frame(pass).VisualAgentCardBounds[card.Id];
                    Assert.Equal(card.Bounds, Current().Bounds);
                    Assert.Equal(AgentCardLayout.SocketWorldAnchor(moved, AgentPlugKind.Rules), Cable().Path.Curve.Start);
                    Assert.Equal(new(moved.X + offset.X, moved.Y + offset.Y), Cable().Path.Curve.End);
                    Assert.NotEqual(beforeMove.Path.Curve.Start, Cable().Path.Curve.Start);
                    Up(movedBody);
                    Assert.Equal(moved, Current().Bounds);
                    Assert.Empty(Frame(pass).VisualAgentCardBounds);
                    Assert.Equal(offset, Slot().RelativeOffset);

                    Assert.True(document.Update(Current() with { AgentPlugs = Current().AgentPlugs! with { Expanded = false } }));
                    clock.Advance(90);
                    Tick(overview);
                    Assert.Equal(0.5, Cable().Trim);
                    Assert.True(document.Undo(desktop));
                    Assert.Equal(0.5, Cable().Trim);
                    clock.Advance(400);
                    Tick(overview);
                    Assert.Equal(1, Cable().Trim);

                    var full = Current();
                    Assert.True(document.Update(full with { B = new(full.B.X, full.A.Y + 60) }));
                    Assert.True(Slot().Deployed);
                    Assert.False(Current().AgentPlugs!.Expanded);
                    clock.Advance(120);
                    Tick(overview);
                    Assert.Equal(0.5, Cable().Trim);
                    Assert.True(document.Undo(desktop));
                    Assert.Equal(1, Cable().Trim);
                    Assert.True(document.Update(full with { B = new(full.B.X, full.A.Y + 60) }));
                    clock.Advance(240);
                    Tick(overview);
                    Assert.Empty(Frame(pass).AgentCables);
                    Assert.True(document.Undo(desktop));

                    var movedLayout = AgentCardLayout.FromDip(view.WorldToDip(Current().Bounds));
                    var movedContact = movedLayout.SocketCenter(AgentCardLayout.PlugSockets[(int)AgentPlugKind.Rules], 1);
                    Down(At(view.DipToLocal(new(movedContact.X, movedContact.Y))));
                    Move(movedBody);
                    AgentCablePose? atReturn = null;
                    void ObserveReturn() => atReturn = Assert.Single(Frame(pass).AgentCables);
                    document.Changed += ObserveReturn;
                    try { Up(movedBody); }
                    finally { document.Changed -= ObserveReturn; }
                    Assert.NotNull(atReturn);
                    Assert.False(atReturn.ShowNode);
                    Assert.Equal(1, atReturn.Trim);
                    Assert.False(Slot().Deployed);
                    Assert.Equal(offset, Slot().RelativeOffset);
                    Assert.False(Cable().ShowNode);
                    clock.Advance(60);
                    Tick(overview);
                    var returning = Cable();
                    Assert.Equal(atReturn.VisibleLength / 2, returning.VisibleLength);
                    Assert.Equal(movedContact, AgentCableRenderer.ProjectDistance(returning, view, 0));
                    clock.Advance(60);
                    Tick(overview);
                    Assert.Empty(Frame(pass).AgentCables);
                    var timer = Field<DispatcherTimer>(overview, "_annotationAnimationTimer");
                    Assert.False(timer.IsEnabled);
                    Assert.True(document.Undo(desktop));
                    for (int i = 0; i < 40; i++)
                    {
                        clock.Advance(16);
                        Tick(overview);
                    }
                    Assert.False(Cable().Animated);
                    Assert.Null(Cable().PulseStart);
                    Assert.False(timer.IsEnabled);
                    Assert.Same(Frame(pass).AgentCables, Frame(second).AgentCables);

                    var bounds = Current().Bounds;
                    var anchor = AgentCardLayout.SocketWorldAnchor(bounds, AgentPlugKind.Rules);
                    var coincident = Slot() with { RelativeOffset = new(anchor.X - bounds.X, anchor.Y - bounds.Y) };
                    Assert.True(document.Update(Current() with { AgentPlugs = new(true, [coincident]) }));
                    Assert.True(Cable().ShowNode);
                    Assert.Equal(0, Cable().Path.Length);
                    Assert.False(timer.IsEnabled);
                }
                finally { passes.Remove(second); }
            }
            finally { folder.Delete(recursive: true); }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void MissionFrameDragUsesCommitMembershipAndPublishesStaticPoseWithReducedMotion()
        => WorkspaceViewTests.OnSta(() =>
        {
            var folder = Directory.CreateTempSubdirectory("canvas-cable-mission-");
            try
            {
                var config = new FakeAppConfig { EnableStartupIntro = false, ReduceStartupMotion = true };
                var mission = new WorkspaceZone { AgentTaskId = "task", Bounds = new() { X = 120, Y = 160, W = 740, H = 430 } };
                using var rig = new WorkspaceHarness(new WorkspaceDocument { Zones = [mission] }, config: config);
                mission.DesktopId = rig.Desktops.CurrentDesktopId;
                rig.Workspace.Start();
                using var overview = new OverviewManager(rig.Canvas, rig.Wm, rig.Api, rig.Input, config,
                    gestureClock: new FakeClock(1000), dwm: new FakeDwmThumbnailApi(), isSpaceHeld: () => false);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachZones(rig.Workspace.Zones);
                overview.AttachPlaceholderWorkspace(rig.Workspace);
                overview.AttachAnnotations(rig.Desktops, Path.Combine(folder.FullName, "annotations.json"));
                overview.TransitionTo(OverviewMode.Zooming);
                var pass = Field<List<OverviewOverlay>>(overview, "_passes").Single(surface => surface.Screen.Primary);
                var offset = new CanvasPoint(420, 160);
                var card = AgentPlugStateTests.Card(mission.DesktopId, 250, 245, 350, 180) with
                {
                    AgentPlugs = new(true, [new(AgentPlugKind.Context, true, offset)])
                };
                var unrelated = AgentPlugStateTests.Card(mission.DesktopId, 650, 275) with { AgentTaskId = "outside-mission" };
                var document = overview.Annotations!;
                document.Put(card);
                document.Put(unrelated);
                var label = ZoneLabelLayout.Get(mission.Bounds, View(overview, pass))!.Value;
                var start = At(new(label.X + 45, label.Y + 10));
                var end = At(new(start.X + 70, start.Y + 35));
                CanvasRect Preview()
                {
                    SendPrimaryMouse(pass, LeftButtonDown, start);
                    SendPrimaryMouse(pass, MouseMove, end);
                    var frame = Frame(pass);
                    var missionCards = document.Items.Where(item => item.DesktopId == mission.DesktopId && !item.InInventory
                        && item.IsAgentCard() && item.AgentTaskId == mission.AgentTaskId).Select(item => item.Id);
                    Assert.Equal(missionCards.Order(), frame.VisualAgentCardBounds.Keys.Order());
                    var moved = frame.VisualAgentCardBounds[card.Id];
                    var pose = Assert.Single(frame.AgentCables);
                    Assert.Equal(AgentCardLayout.SocketWorldAnchor(moved, AgentPlugKind.Context), pose.Path.Curve.Start);
                    Assert.Equal(new(moved.X + offset.X, moved.Y + offset.Y), pose.Path.Curve.End);
                    Assert.False(pose.Animated);
                    Assert.Null(pose.PulseStart);
                    Assert.Equal(card.Bounds, document.Items.Single(item => item.Id == card.Id).Bounds);
                    return moved;
                }
                var expected = Preview();
                overview.HandleEscape();
                Assert.Empty(Frame(pass).VisualAgentCardBounds);
                Assert.Equal(AgentCardLayout.SocketWorldAnchor(card.Bounds, AgentPlugKind.Context), Assert.Single(Frame(pass).AgentCables).Path.Curve.Start);

                Assert.Equal(expected, Preview());
                SendPrimaryMouse(pass, LeftButtonUp, end);
                var saved = document.Items.Single(item => item.Id == card.Id);
                Assert.Equal(expected, saved.Bounds);
                Assert.Equal(offset, Assert.Single(saved.AgentPlugs!.Slots!.Value).RelativeOffset);
                Assert.Equal(unrelated.Bounds, document.Items.Single(item => item.Id == unrelated.Id).Bounds);
                Assert.Empty(Frame(pass).VisualAgentCardBounds);
            }
            finally { folder.Delete(recursive: true); }
        });

    private static MouseEventArgs At(CanvasPoint point) =>
        new(MouseButtons.Left, 1, (int)Math.Round(point.X), (int)Math.Round(point.Y), 0);

    internal static CanvasViewTransform View(OverviewManager overview, OverviewOverlay pass)
    {
        var camera = overview.ViewCamera;
        var screen = pass.Screen.Bounds;
        double dpi = pass.MonitorDpi / 96.0;
        return new(camera.X, camera.Y, camera.Zoom, new(screen.X, screen.Y, screen.Width, screen.Height), dpi, dpi);
    }

    internal static OverviewAnnotationSnapshot Frame(OverviewOverlay pass) =>
        Field<OverviewAnnotationSnapshot>(pass.AnnotationSurface!, "_frame");

    internal static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, PrivateInstance)!.GetValue(owner)!;

    internal static void Tick(OverviewManager overview) =>
        typeof(OverviewManager).GetMethod("TickAnnotationAnimation", PrivateInstance)!.Invoke(overview, null);

    internal static void SendPrimaryMouse(OverviewOverlay pass, uint message, MouseEventArgs e)
    {
        // Win32 truncates and sign-extends each coordinate independently, including captured negative positions.
        uint packed = unchecked((ushort)checked((short)e.X)) | ((uint)unchecked((ushort)checked((short)e.Y)) << 16);
        nuint buttons = message == LeftButtonUp ? 0u : 1u; // MK_LBUTTON
        PInvoke.SendMessage((HWND)pass.Handle, message, (WPARAM)buttons, (LPARAM)(nint)packed);
    }

    internal static Screen ScreenWithBounds(Screen original, Rectangle bounds)
    {
        // Keep the real monitor handle for WinForms, with deterministic nonoverlapping virtual bounds.
        var clone = (Screen)typeof(object).GetMethod("MemberwiseClone", PrivateInstance)!.Invoke(original, null)!;
        var field = typeof(Screen).GetFields(PrivateInstance)
            .Single(field => field.FieldType == typeof(Rectangle) && field.Name.EndsWith("bounds", StringComparison.OrdinalIgnoreCase));
        field.SetValue(clone, bounds);
        return clone;
    }

    internal static void SetDpi(IntPtr handle, Rectangle bounds, int dpi)
    {
        var rect = new RECT { left = bounds.Left, top = bounds.Top, right = bounds.Right, bottom = bounds.Bottom };
        var address = Marshal.AllocHGlobal(Marshal.SizeOf<RECT>());
        try
        {
            Marshal.StructureToPtr(rect, address, false);
            nuint value = (nuint)dpi;
            PInvoke.SendMessage((HWND)handle, PInvoke.WM_DPICHANGED, (WPARAM)(value | value << 16), (LPARAM)address);
        }
        finally { Marshal.FreeHGlobal(address); }
    }
}
