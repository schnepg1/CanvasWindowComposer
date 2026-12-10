using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Threading;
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
                TickAnimation(overview);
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
                var menu = Assert.IsType<ContextMenuStrip>(overview.AnnotationContextMenu);
                Assert.Equal(1, CanvasZOrder.ActivePriorityPopupCount);
                var profile = Assert.Single(menu.Items.OfType<ToolStripMenuItem>(), item => item.Text == "Agent Profile");
                profile.ShowDropDown();
                Assert.Equal(2, CanvasZOrder.ActivePriorityPopupCount);
                overview.RefreshConfig();
                var dock = Assert.IsType<UnifiedDockWindow>(overview.UnifiedDock);
                var dockHandle = new WindowInteropHelper(dock).Handle;
                Assert.True(menu.Visible);
                Assert.True(profile.DropDown.Visible);
                Assert.True(CanvasZOrder.IsWindowAbove(profile.DropDown.Handle, menu.Handle));
                Assert.True(CanvasZOrder.IsWindowAbove(menu.Handle, dockHandle));
                profile.HideDropDown();
                Assert.True(menu.Visible);
                Assert.Equal(1, CanvasZOrder.ActivePriorityPopupCount);
                pass.OnMouseMoved!(pass, Gear());
                Assert.Null(FrameHover());
                Assert.True(overview.CloseActiveMenus());
                Assert.Equal(0, CanvasZOrder.ActivePriorityPopupCount);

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
                NotifyMonitorDpiChanged(pass.Handle, pass.Bounds, pass.MonitorDpi);
                Assert.Null(FrameHover());

                // Exercise pass ownership even on test machines with a single physical monitor.
                using (var otherPass = new OverviewOverlay(pass.Screen))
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
                Assert.True(pass.Capture); // A settled socket owns the press even when it ends as a click.
                pass.OnMouseButtonUp!(pass, EventAt(role.X, role.Y, MouseButtons.Left, 1));
                Assert.Equal(rev + 2, document.Revision);
                Assert.True(Assert.Single(Assert.Single(document.Items).AgentPlugs!.Slots!.Value).Deployed);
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

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void PublishedAndTimerFramesShareSamplesAcrossMonitorPasses()
        => WithPlugOverview((overview, pass, clock, card, frames) =>
        {
            var document = overview.Annotations!;
            var passes = Field<List<OverviewOverlay>>(overview, "_passes");
            using var second = new OverviewOverlay(pass.Screen, useSharedAnnotationClock: true) { Bounds = pass.Bounds };
            second.SetDrawingLayers(Field<IReadOnlyList<IOverviewAnnotationLayer>>(overview, "_drawingLayers"));
            second.Show();
            passes.Add(second);
            try
            {
                var tracks = Field<Dictionary<Guid, AgentPlugAnimationState>>(overview, "_plugTransitions");
                var start = clock.Now;
                Assert.True(document.Update(card with { AgentPlugs = new(true) }));
                var firstSurface = Assert.IsType<OverviewAnnotationSurface>(pass.AnnotationSurface);
                var secondSurface = Assert.IsType<OverviewAnnotationSurface>(second.AnnotationSurface);
                var timer = Field<DispatcherTimer>(overview, "_annotationAnimationTimer");
                Assert.True(timer.IsEnabled);

                AgentPlugAnimationSample Draw(OverviewAnnotationSurface surface, long timestamp)
                {
                    DrawSurface(surface);
                    Assert.Equal(timestamp, frames.Timestamp);
                    return tracks.TryGetValue(card.Id, out var track)
                        ? track.Sample(frames.Timestamp) : AgentPlugAnimationSample.Settled(true);
                }

                Assert.Equal(0, Draw(firstSurface, start).Context);
                clock.Now = start + 64;
                Assert.Equal(0, Draw(secondSurface, start).Context);
                TickAnimation(overview);
                var beforeStagger = Draw(firstSurface, start + 64);
                clock.Advance(2);
                Assert.Equal(0, beforeStagger.Context);
                Assert.Equal(beforeStagger, Draw(secondSurface, start + 64));

                TickAnimation(overview);
                var afterStagger = Draw(firstSurface, start + 66);
                Assert.True(afterStagger.Context > 0);
                Assert.Equal(afterStagger, Draw(secondSurface, start + 66));

                clock.Now = start + 374;
                TickAnimation(overview);
                var beforeEnd = Draw(firstSurface, start + 374);
                clock.Advance(2);
                Assert.True(beforeEnd.IsAnimating);
                Assert.True(Field<MissionCardLayer>(overview, "_missionCards").HasAnimatedContent);
                Assert.Equal(beforeEnd, Draw(secondSurface, start + 374));

                TickAnimation(overview);
                Assert.Empty(tracks);
                Assert.False(timer.IsEnabled);
                var end = AgentPlugAnimationSample.Settled(true);
                Assert.Equal(end, Draw(firstSurface, start + 376));
                Assert.Equal(end, Draw(secondSurface, start + 376));
            }
            finally { passes.Remove(second); }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void MonitorScaleChangeClearsHoverAndKeepsDrawnAndPickedChromeAligned()
        => WithPlugOverview((overview, pass, clock, card, frames) =>
        {
            Assert.True(overview.Annotations!.Update(card with { AgentPlugs = new(true) }));
            clock.Advance(375);
            TickAnimation(overview);
            var surface = Assert.IsType<OverviewAnnotationSurface>(pass.AnnotationSurface);
            var source = Assert.IsType<HwndSource>(System.Windows.PresentationSource.FromVisual(surface));
            var scheduler = Field<OverviewFrameScheduler>(overview, "_visualFrames");

            void ChangeScale(int dpi)
            {
                NotifyMonitorDpiChanged(source.Handle, pass.Bounds, dpi);
                NotifyMonitorDpiChanged(pass.Handle, pass.Bounds, dpi);
                Assert.Equal(dpi, pass.MonitorDpi);
                DrawSurface(surface);
                Assert.Equal(dpi / 96.0, frames.View.DpiX);
                Assert.Null(frames.ByMonitor[(pass.OriginX, pass.OriginY)]);
            }

            (System.Windows.Rect Gear, System.Windows.Rect Role) FindDrawnChrome()
            {
                var drawings = GeometryDrawings(DrawSurface(surface)).ToArray();
                var layout = AgentCardLayout.FromDip(frames.View.WorldToDip(card.Bounds));
                // The badge panel draws one DIP smaller than its picked rect on each side.
                double panelWidth = AgentCardLayout.PlugGearSize * layout.Scale - 1;
                var gear = Assert.Single(drawings, drawing => drawing.Geometry is RectangleGeometry { RadiusX: 6 } rect
                    && Math.Abs(rect.Rect.Width - panelWidth) < 0.01 && drawing.Pen?.Thickness == 1).Bounds;
                var socket = Assert.Single(drawings, drawing => drawing.Geometry is EllipseGeometry
                    && drawing.Pen?.Brush is SolidColorBrush brush && brush.Color == AgentCardLayout.PlugSockets[0].Color).Bounds;
                Assert.Equal(layout.PlugGearRect!.Value, gear);
                Assert.Equal(layout.SocketRect(AgentCardLayout.PlugSockets[0], 1), socket);
                return (gear, socket);
            }

            AgentPlugChromeHit? Hover(System.Windows.Rect bounds, double yOffset = 0)
            {
                var px = frames.View.DipToLocal(new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2 + yOffset));
                pass.OnMouseMoved!(pass, new(MouseButtons.None, 0, (int)Math.Round(px.X), (int)Math.Round(px.Y), 0));
                scheduler.Flush();
                return frames.ByMonitor[(pass.OriginX, pass.OriginY)];
            }

            ChangeScale(96);
            var at100 = FindDrawnChrome();
            Assert.Equal(new AgentPlugChromeHit(card.Id, null), Hover(at100.Gear));
            Assert.Equal(new AgentPlugChromeHit(card.Id, AgentPlugKind.Role), Hover(at100.Role));

            ChangeScale(144);
            var at150 = FindDrawnChrome();
            Assert.NotEqual(at100.Gear, at150.Gear);
            Assert.NotEqual(at100.Role, at150.Role);
            // The badge moved with the header, so its new box still picks the gear.
            Assert.Equal(new AgentPlugChromeHit(card.Id, null), Hover(at150.Gear));
            Assert.Equal(new AgentPlugChromeHit(card.Id, AgentPlugKind.Role), Hover(at150.Role));
        });

    private static void WithPlugOverview(
        Action<OverviewManager, OverviewOverlay, FakeClock, CanvasAnnotation, HoverFrames> run)
        => WorkspaceViewTests.OnSta(() =>
        {
            var folder = Directory.CreateTempSubdirectory("canvas-plug-frame-");
            try
            {
                var desktop = Guid.NewGuid();
                var clock = new FakeClock(1000);
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false };
                using var wm = new WindowManager(canvas, api, config, input, clock);
                using var overview = new OverviewManager(canvas, wm, api, input, config, gestureClock: clock,
                    prefersReducedStartupMotion: () => false, isSpaceHeld: () => false);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachAnnotations(new FakeVirtualDesktops { CurrentDesktopId = desktop }, Path.Combine(folder.FullName, "annotations.json"));
                var frames = new HoverFrames(() => Field<MissionCardLayer>(overview, "_missionCards").HasAnimatedContent);
                overview.SetCanvasTool(null, [frames]);
                overview.TransitionTo(OverviewMode.Zooming);
                var pass = Assert.IsType<OverviewOverlay>(Control.FromHandle(overview.MonitorHandles[0]));
                var origin = frames.View.LocalToWorld(new(240, 220));
                var card = AgentPlugStateTests.Card(desktop, origin.X, origin.Y, 420 / frames.View.Zoom, 210 / frames.View.Zoom);
                overview.Annotations!.Put(card);
                run(overview, pass, clock, card, frames);
            }
            finally { folder.Delete(recursive: true); }
        });

    private static DrawingGroup DrawSurface(OverviewAnnotationSurface surface)
    {
        // Draw the staged WPF snapshot without pumping the dispatcher between monitor passes.
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            typeof(OverviewAnnotationSurface).GetMethod("OnRender", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(surface, [dc]);
        return visual.Drawing;
    }

    private static IEnumerable<GeometryDrawing> GeometryDrawings(Drawing drawing) => drawing switch
    {
        GeometryDrawing geometry => [geometry],
        DrawingGroup group => group.Children.SelectMany(GeometryDrawings),
        _ => []
    };

    private static T Field<T>(OverviewManager owner, string name) =>
        (T)typeof(OverviewManager).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;

    private static void NotifyMonitorDpiChanged(IntPtr handle, System.Drawing.Rectangle bounds, int dpi)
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

    private static void TickAnimation(OverviewManager overview) =>
        typeof(OverviewManager).GetMethod("TickAnnotationAnimation", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overview, null);

    private sealed class HoverFrames(Func<bool> getRenderDemand) : IOverviewAnnotationLayer
    {
        public Dictionary<(int, int), AgentPlugChromeHit?> ByMonitor { get; } = new();
        public long Timestamp { get; private set; }
        public bool RenderDemand { get; private set; }
        public CanvasViewTransform View { get; private set; }

        public void Draw(DrawingContext dc, OverviewAnnotationContext context)
        {
            ByMonitor[(context.Frame.Screen.X, context.Frame.Screen.Y)] = context.Frame.AgentPlugHover;
            Timestamp = context.Timestamp;
            RenderDemand = getRenderDemand();
            View = context.View;
        }
    }
}
