using System.Reflection;
using System.Windows.Forms;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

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
                var config = new FakeAppConfig { EnableStartupIntro = false, ReduceStartupMotion = true };
                var desktops = new FakeVirtualDesktops { CurrentDesktopId = desktop };
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachAnnotations(desktops, Path.Combine(folder.FullName, "annotations.json"));
                var frames = new HoverFrames();
                overview.SetCanvasTool(null, [frames]);
                overview.TransitionTo(OverviewMode.Zooming);
                var pass = Assert.IsType<OverviewOverlay>(Control.FromHandle(overview.MonitorHandles[0]));
                var camera = overview.ViewCamera;
                var monitor = pass.Screen.Bounds;
                double dpi = pass.DeviceDpi / 96.0;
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
                var scheduler = (OverviewFrameScheduler)typeof(OverviewManager)
                    .GetField("_visualFrames", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(overview)!;
                AgentPlugChromeHit? FrameHover()
                {
                    // Flush only what the input path requested, without draining unrelated desktop input.
                    scheduler.Flush();
                    return frames.ByMonitor.GetValueOrDefault(monitor.X);
                }

                pass.OnMouseMoved!(pass, Gear());
                Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                var rev = document.Revision;
                pass.OnMouseButtonDown!(pass, Gear(MouseButtons.Left, 1));
                pass.OnMouseButtonUp!(pass, Gear(MouseButtons.Left, 1));
                pass.OnMouseButtonDown!(pass, Gear(MouseButtons.Left, 2));
                pass.OnMouseDoubleClicked!(pass, Gear(MouseButtons.Left, 2));
                pass.OnMouseButtonUp!(pass, Gear(MouseButtons.Left, 2));
                Assert.Equal(rev + 1, document.Revision);
                Assert.True(Assert.Single(document.Items).AgentPlugs!.Expanded);
                Assert.Equal(camera, overview.ViewCamera);
                Assert.Null(FrameHover());

                var role = layout.SocketCenter(AgentCardLayout.PlugSockets[0], 1);
                pass.OnMouseMoved!(pass, EventAt(role.X, role.Y));
                Assert.Equal(new AgentPlugChromeHit(card.Id, AgentPlugKind.Role), FrameHover());
                typeof(Control).GetMethod("OnMouseLeave", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(pass, [EventArgs.Empty]);
                Assert.Null(FrameHover());

                var gearEvent = Gear();
                var modified = new CanvasPointer(0, new(gearEvent.X, gearEvent.Y), CanvasPointerButton.Left,
                    CanvasModifiers.Control, view);
                Assert.False(overview.TryInspectMission(modified));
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
                pass.OnMouseMoved!(pass, Gear());
                Assert.Equal(new AgentPlugChromeHit(card.Id, null), FrameHover());
                pass.OnCaptureLost!(pass);
                Assert.Null(FrameHover());

                pass.OnMouseButtonDown!(pass, EventAt(role.X, role.Y, MouseButtons.Left, 1));
                Assert.True(pass.Capture); // No plug gesture owns the input. Canvas pan took the empty point.
                pass.OnMouseButtonUp!(pass, EventAt(role.X, role.Y, MouseButtons.Left, 1));
                Assert.Equal(rev + 1, document.Revision);
                pass.OnMouseButtonDown!(pass, avatarEvent);
                Assert.Equal("claude", Assert.Single(document.Items).AgentRole);
            }
            finally { folder.Delete(recursive: true); }
        });

    private sealed class HoverFrames : IOverviewAnnotationLayer
    {
        public Dictionary<int, AgentPlugChromeHit?> ByMonitor { get; } = new();

        public void Draw(DrawingContext dc, OverviewAnnotationContext context) =>
            ByMonitor[context.Frame.Screen.X] = context.Frame.AgentPlugHover;
    }
}
