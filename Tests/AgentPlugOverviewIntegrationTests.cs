using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Media;
using CanvasDesktop.CanvasView;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentPlugOverviewIntegrationTests
{
    [Fact]
    [Trait("Category", "NativeRendering")]
    public void GearDoubleClickTogglesOnceAndLivePassPublishesAndClearsHover()
        => WorkspaceViewTests.OnSta(() =>
        {
            var folder = Directory.CreateTempSubdirectory("canvas-plug-overview-");
            try
            {
                var desktop = Guid.NewGuid();
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false, DesktopPanMomentum = false };
                var clock = new FakeClock(1000);
                bool spaceHeld = false;
                var desktops = new FakeVirtualDesktops { CurrentDesktopId = desktop };
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config, gestureClock: clock,
                    prefersReducedStartupMotion: () => false, isSpaceHeld: () => spaceHeld);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachAnnotations(desktops, Path.Combine(folder.FullName, "annotations.json"));
                var layer = Field<MissionCardLayer>(overview, "_missionCards");
                var transitions = Field<Dictionary<Guid, AgentPlugAnimationState>>(overview, "_plugTransitions");
                var frames = new HoverFrames(() => layer.HasAnimatedContent);
                overview.SetCanvasTool(null, [frames]);
                overview.TransitionTo(OverviewMode.Zooming);
                var pass = Assert.IsType<OverviewOverlay>(Control.FromHandle(overview.MonitorHandles[0]));
                var camera = overview.ViewCamera;
                var monitor = pass.Screen.Bounds;
                double dpi = pass.MonitorDpi / 96.0;
                var view = new CanvasViewTransform(camera.X, camera.Y, camera.Zoom,
                    new(monitor.X, monitor.Y, monitor.Width, monitor.Height), dpi, dpi);
                var topLeft = view.LocalToWorld(view.DipToLocal(new(180, 130)));
                double scale = dpi / camera.Zoom;
                var card = AgentPlugStateTests.Card(desktop, topLeft.X, topLeft.Y, 280 * scale, 140 * scale);
                var document = overview.Annotations!;
                document.Put(card);
                var layout = AgentCardLayout.FromDip(view.WorldToDip(card.Bounds));
                var badge = layout.PlugGearRect!.Value;
                MouseEventArgs EventAt(double x, double y, MouseButtons button = MouseButtons.None, int clicks = 0)
                {
                    var local = view.DipToLocal(new(x, y));
                    return new(button, clicks, (int)Math.Round(local.X), (int)Math.Round(local.Y), 0);
                }
                MouseEventArgs Gear(MouseButtons button = MouseButtons.None, int clicks = 0) =>
                    EventAt(badge.Left + 10, badge.Top + 7, button, clicks);
                var scheduler = Field<OverviewFrameScheduler>(overview, "_visualFrames");
                AgentPlugChromeHit? FrameHover()
                {
                    // Flush only what the input path requested, without draining unrelated desktop input.
                    scheduler.Flush();
                    return frames.ByMonitor.GetValueOrDefault((monitor.X, monitor.Y));
                }

                Assert.False(layer.HasAnimatedContent);
                pass.OnMouseMoved!(pass, Gear());
                Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                var rev = document.Revision;
                pass.OnMouseButtonDown!(pass, Gear(MouseButtons.Left, 1));
                Assert.Equal(clock.Now, frames.Timestamp);
                Assert.True(frames.RenderDemand);
                Assert.Equal(0, transitions[card.Id].Sample(clock.Now).Role);
                pass.OnMouseButtonUp!(pass, Gear(MouseButtons.Left, 1));
                pass.OnMouseButtonDown!(pass, Gear(MouseButtons.Left, 2));
                pass.OnMouseDoubleClicked!(pass, Gear(MouseButtons.Left, 2));
                pass.OnMouseButtonUp!(pass, Gear(MouseButtons.Left, 2));
                Assert.Equal(rev + 1, document.Revision);
                Assert.True(Assert.Single(document.Items).AgentPlugs!.Expanded);
                Assert.Equal(camera, overview.ViewCamera);
                Assert.Null(FrameHover());

                var role = layout.SocketCenter(AgentCardLayout.PlugSockets[0], 1);
                clock.Advance(90);
                pass.OnMouseMoved!(pass, EventAt(role.X, role.Y));
                Assert.Null(FrameHover());
                Assert.True(layer.HasAnimatedContent);
                clock.Advance(285);
                Assert.False(layer.HasAnimatedContent);
                Assert.Empty(transitions);
                Assert.Null(FrameHover());
                pass.OnMouseMoved!(pass, EventAt(role.X, role.Y));
                Assert.Equal(new AgentPlugChromeHit(card.Id, AgentPlugKind.Role), FrameHover());
                typeof(Control).GetMethod("OnMouseLeave", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(pass, [EventArgs.Empty]);
                Assert.Null(FrameHover());

                var gearEvent = Gear();
                var modifiers = typeof(OverviewManager).GetField("_dispatchInteractionKeys", BindingFlags.Instance | BindingFlags.NonPublic)!;
                modifiers.SetValue(overview, Keys.Control);
                try
                {
                    pass.OnMouseButtonDown!(pass, Gear(MouseButtons.Left, 1));
                    pass.OnMouseButtonUp!(pass, Gear(MouseButtons.Left, 1));
                }
                finally { modifiers.SetValue(overview, null); }
                Assert.Equal(rev + 1, document.Revision);
                var avatar = layout.AvatarRect!.Value;
                var avatarEvent = EventAt(avatar.Left + 8, avatar.Top + 8, MouseButtons.Left, 1);
                Assert.True(overview.TryShowAnnotationContextMenu(pass, new(avatarEvent.X, avatarEvent.Y)));
                pass.OnMouseMoved!(pass, Gear());
                Assert.Null(FrameHover());
                Assert.True(overview.CloseActiveMenus());

                pass.OnMouseMoved!(pass, Gear());
                Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                pass.OnKey!(pass, new KeyEventArgs(Keys.Space));
                Assert.Null(FrameHover());
                spaceHeld = true;
                pass.OnMouseButtonDown!(pass, Gear(MouseButtons.Left, 1));
                Assert.True(pass.Capture);
                pass.OnMouseButtonUp!(pass, Gear(MouseButtons.Left, 1));
                spaceHeld = false;
                Assert.Equal(rev + 1, document.Revision);
                pass.OnMouseMoved!(pass, Gear());
                Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                pass.OnCaptureLost!(pass);
                Assert.Null(FrameHover());
                pass.OnMouseMoved!(pass, Gear());
                Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                typeof(Form).GetMethod("OnDeactivate", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(pass, [EventArgs.Empty]);
                Assert.Null(FrameHover());
                pass.OnMouseMoved!(pass, Gear());
                Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                NotifyMonitorDpiChanged(pass);
                Assert.Null(FrameHover());

                // Exercise pass ownership even on test machines with a single physical monitor.
                using (var otherPass = new OverviewOverlay(pass.Screen, clock))
                {
                    var otherPointer = new CanvasPointer(1, new(gearEvent.X, gearEvent.Y),
                        CanvasPointerButton.None, CanvasModifiers.None, view);
                    var observe = typeof(OverviewManager).GetMethod("ObserveAgentPlugHover", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var hoverForPass = typeof(OverviewManager).GetMethod("AgentPlugHoverForPass", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    pass.OnMouseMoved!(pass, Gear());
                    Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                    Assert.Equal(true, observe.Invoke(overview, [otherPass, otherPointer]));
                    Assert.Null(FrameHover());
                    typeof(Control).GetMethod("OnMouseLeave", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(pass, [EventArgs.Empty]);
                    Assert.Equal(new AgentPlugChromeHit(card.Id, null), hoverForPass.Invoke(overview, [otherPass]));
                    pass.OnMouseMoved!(pass, Gear());
                    Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                }

                pass.OnMouseButtonDown!(pass, EventAt(role.X, role.Y, MouseButtons.Left, 1));
                Assert.True(pass.Capture); // No plug gesture owns the input. Canvas pan took the empty point.
                pass.OnMouseButtonUp!(pass, EventAt(role.X, role.Y, MouseButtons.Left, 1));
                Assert.Equal(rev + 1, document.Revision);
                pass.OnMouseButtonDown!(pass, avatarEvent);
                Assert.Equal("claude", Assert.Single(document.Items).AgentRole);

                CanvasAnnotation Current() => Assert.Single(document.Items);
                void SetExpanded(bool expanded)
                {
                    var current = Current();
                    Assert.True(document.Update(current with { AgentPlugs = current.AgentPlugs! with { Expanded = expanded } }));
                }

                SetExpanded(false);
                clock.Advance(90);
                var closing = transitions[card.Id].Sample(clock.Now);
                Assert.True(document.Undo(desktop));
                Assert.Equal(closing, transitions[card.Id].Sample(clock.Now));
                Assert.True(document.Undo(desktop, redo: true));
                Assert.Equal(closing, transitions[card.Id].Sample(clock.Now));

                pass.OnMouseMoved!(pass, Gear());
                Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                pass.OnWheel!(pass, gearEvent.X, gearEvent.Y, -120, false, false, false);
                Assert.True(overview.ViewCamera.Zoom < camera.Zoom);
                Assert.Null(FrameHover());
                Assert.Empty(transitions);
                Assert.False(layer.HasAnimatedContent);
                clock.Advance(400);

                config.ReduceStartupMotion = true;
                SetExpanded(true);
                Assert.False(layer.HasAnimatedContent);
                config.ReduceStartupMotion = false;
                SetExpanded(false);
                Assert.True(layer.HasAnimatedContent);
                pass.OnMouseButtonDown!(pass, Gear(MouseButtons.Middle, 1));
                pass.OnMouseMoved!(pass, new(MouseButtons.Middle, 0, gearEvent.X + 4, gearEvent.Y + 4, 0));
                Assert.Null(FrameHover());
                Assert.Empty(transitions);
                pass.OnMouseButtonUp!(pass, Gear(MouseButtons.Middle, 1));

                SetExpanded(true);
                Assert.True(layer.HasAnimatedContent);
                var full = Current();
                Assert.True(document.Update(full with { B = new(full.B.X, full.A.Y + 60) }));
                Assert.False(Current().AgentPlugs!.Expanded);
                Assert.Empty(transitions);
                Assert.True(document.Undo(desktop));
                Assert.True(Current().AgentPlugs!.Expanded);
                Assert.False(layer.HasAnimatedContent);

                SetExpanded(false);
                Assert.True(layer.HasAnimatedContent);
                document.Delete(desktop, card.Id);
                Assert.Empty(transitions);
                Assert.True(document.Undo(desktop));
                SetExpanded(true);
                Assert.True(layer.HasAnimatedContent);
                desktops.SwitchTo(Guid.NewGuid());
                Assert.Empty(transitions);
                desktops.SwitchTo(desktop);
                Assert.False(layer.HasAnimatedContent);

                SetExpanded(false);
                Assert.True(layer.HasAnimatedContent);
                overview.TransitionTo(OverviewMode.Hidden);
                Assert.Empty(transitions);
                overview.TransitionTo(OverviewMode.Zooming);
                SetExpanded(true);
                Assert.True(layer.HasAnimatedContent);
                overview.Dispose();
                Assert.Empty(transitions);
            }
            finally { folder.Delete(recursive: true); }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void PlugChromeSuppressesWindowPeekAndLiveInputTakesPriorityOverTheGear()
        => WorkspaceViewTests.OnSta(() =>
        {
            var folder = Directory.CreateTempSubdirectory("canvas-plug-window-routing-");
            try
            {
                using var source = new Form();
                var desktop = Guid.NewGuid();
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var clock = new FakeClock(1000);
                var config = new FakeAppConfig { EnableStartupIntro = false, ReduceStartupMotion = true };
                var pointerApi = new OverviewWindowInteractionTests.PointerApi();
                var screen = Screen.AllScreens[0].Bounds;
                int left = screen.X + 100, top = screen.Y + 100;
                source.Bounds = new(left, top, 800, 520);
                api.AddWindow(source.Handle, left, top, 800, 520, title: "Editor");
                canvas.SetWindow(source.Handle, left, top, 800, 520);
                using var wm = new WindowManager(canvas, api, config, input, clock);
                using var overview = new OverviewManager(canvas, wm, api, input, config, gestureClock: clock,
                    dwm: new FakeDwmThumbnailApi(), interactionApi: pointerApi, isSpaceHeld: () => false);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachAnnotations(new FakeVirtualDesktops { CurrentDesktopId = desktop }, Path.Combine(folder.FullName, "annotations.json"));
                overview.TransitionTo(OverviewMode.Zooming);
                var pass = Assert.IsType<OverviewOverlay>(Control.FromHandle(overview.MonitorHandles[0]));
                pass.OnWheel!(pass, 0, 0, -360, false, false, false);
                clock.Advance(400);
                var camera = overview.ViewCamera;
                Assert.True(camera.Zoom < CanvasPeekLayout.MaximumHoverZoom);
                double dpi = pass.MonitorDpi / 96.0;
                var view = new CanvasViewTransform(camera.X, camera.Y, camera.Zoom,
                    new(screen.X, screen.Y, screen.Width, screen.Height), dpi, dpi);
                double scale = dpi / camera.Zoom;
                var card = AgentPlugStateTests.Card(desktop, left + 170, top + 175, 280 * scale, 140 * scale)
                    with { AgentPlugs = new(true) };
                var document = overview.Annotations!;
                document.Put(card);
                var layout = AgentCardLayout.FromDip(view.WorldToDip(card.Bounds));
                var badge = layout.PlugGearRect!.Value;
                var gearPoint = view.DipToLocal(new(badge.Left + 10, badge.Top + 7));
                var socketPoint = layout.SocketCenter(AgentCardLayout.PlugSockets[0], 1);
                var socketLocal = view.DipToLocal(new(socketPoint.X, socketPoint.Y));
                var backgroundPoint = view.WorldToLocal(new CanvasPoint(left + 400, top + 340));
                static MouseEventArgs At(CanvasPoint point, MouseButtons button = MouseButtons.None, int clicks = 0) =>
                    new(button, clicks, (int)Math.Round(point.X), (int)Math.Round(point.Y), 0);

                pass.OnMouseMoved!(pass, At(backgroundPoint));
                Assert.Equal(CanvasPeekState.DwellHovering, overview.PeekState);
                pass.OnMouseMoved!(pass, At(gearPoint));
                Assert.Equal(CanvasPeekState.Hidden, overview.PeekState);
                pass.OnMouseMoved!(pass, At(backgroundPoint));
                Assert.Equal(CanvasPeekState.DwellHovering, overview.PeekState);
                pass.OnMouseMoved!(pass, At(socketLocal));
                Assert.Equal(CanvasPeekState.Hidden, overview.PeekState);

                Assert.True(overview.BeginWindowInteraction(pass, source.Handle));
                long revision = document.Revision;
                pass.OnMouseButtonDown!(pass, At(gearPoint, MouseButtons.Left, 1));
                pass.OnMouseButtonUp!(pass, At(gearPoint, MouseButtons.Left, 1));
                Assert.Contains(pointerApi.Messages, message => message.Id == 0x201);
                Assert.Contains(pointerApi.Messages, message => message.Id == 0x202);
                Assert.Equal(revision, document.Revision);
                Assert.True(Assert.Single(document.Items).AgentPlugs!.Expanded);
            }
            finally { folder.Delete(recursive: true); }
        });

    private static T Field<T>(OverviewManager owner, string name) =>
        (T)typeof(OverviewManager).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void NotifyMonitorDpiChanged(OverviewOverlay pass)
    {
        var bounds = pass.Bounds;
        var rect = new RECT { left = bounds.Left, top = bounds.Top, right = bounds.Right, bottom = bounds.Bottom };
        var address = Marshal.AllocHGlobal(Marshal.SizeOf<RECT>());
        try
        {
            Marshal.StructureToPtr(rect, address, false);
            nuint dpi = (nuint)pass.MonitorDpi;
            PInvoke.SendMessage((HWND)pass.Handle, PInvoke.WM_DPICHANGED, (WPARAM)(dpi | dpi << 16), (LPARAM)address);
        }
        finally { Marshal.FreeHGlobal(address); }
    }

    private sealed class HoverFrames(Func<bool> getRenderDemand) : IOverviewAnnotationLayer
    {
        public Dictionary<(int, int), AgentPlugChromeHit?> ByMonitor { get; } = new();
        public long Timestamp { get; private set; }
        public bool RenderDemand { get; private set; }

        public void Draw(DrawingContext dc, OverviewAnnotationContext context)
        {
            ByMonitor[(context.Frame.Screen.X, context.Frame.Screen.Y)] = context.Frame.AgentPlugHover;
            Timestamp = context.Timestamp;
            RenderDemand = getRenderDemand();
        }
    }
}
