using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class AgentSessionsOverviewTests
{
    private static (OverviewManager Overview, Guid Desktop, string Folder) Create(bool animate = false)
    {
        var desktop = Guid.NewGuid();
        var folder = Path.Combine(Path.GetTempPath(), "agent_sessions_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        var input = new FakeInputRouter();
        var config = new FakeAppConfig { EnableStartupIntro = false, AnimateWindowNavigation = animate };
        var desktops = new FakeVirtualDesktops { CurrentDesktopId = desktop };
        var wm = new WindowManager(canvas, api, config, input, new FakeClock());
        var overview = new OverviewManager(canvas, wm, api, input, config, new FakeScreens());
        overview.HerdrSessions = new MockAgentSessionManager();
        overview.AttachAnnotations(desktops, Path.Combine(folder, "annotations.json"));
        overview.TransitionTo(OverviewMode.Zooming);
        return (overview, desktop, folder);
    }

    private static CanvasAnnotation Card(Guid desktop, string text = "Codex")
        => new(Guid.NewGuid(), desktop, AnnotationKind.Text, new(400, 300), new(680, 440),
            Text: text, AgentTaskId: "session-task", AgentRole: "codex");

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void RenamePersistsAndUpdatesTheLiveDrawerWithoutRelinkingTheSession()
        => WorkspaceViewTests.OnSta(() =>
        {
            var (overview, desktop, folder) = Create();
            try
            {
                var card = Card(desktop, "Original title\nCard details");
                overview.Annotations!.Put(card);
                ((MockAgentSessionManager)overview.HerdrSessions).Sessions =
                    [new("t0", "live", "idle", null) { Name = card.Id.ToString("N") }];
                overview.ToggleAgentSessions();
                var drawer = overview.AgentSessionsDrawer!;
                Assert.True(drawer.State.IsOpen);
                var panel = drawer.Panel;
                panel.SetFilter("original t0");
                Assert.Equal(1, panel.VisibleRowCount);
                panel.SetFilter("reviewer t0");
                Assert.Equal(0, panel.VisibleRowCount);

                Assert.True(overview.RenameAgentCard(card.Id, "  Reviewer  "));
                Assert.Equal("Reviewer", new MissionAgentCard(overview.Annotations.Items.Single()).Name);
                Assert.True(drawer.State.IsOpen);
                Assert.Equal(1, panel.VisibleRowCount);
                var saved = new AnnotationPersistence(Path.Combine(folder, "annotations.json")).Document.Items.Single();
                Assert.Equal("Reviewer", new MissionAgentCard(saved).Name);
                Assert.Equal(card with { AgentName = "Reviewer" }, saved);

                Assert.True(overview.Annotations.Undo(desktop));
                Assert.Equal(0, panel.VisibleRowCount);
                Assert.True(overview.Annotations.Undo(desktop, redo: true));
                Assert.Equal(1, panel.VisibleRowCount);

                Assert.False(overview.RenameAgentCard(card.Id, "Two\nlines"));
                Assert.True(overview.RenameAgentCard(card.Id, " "));
                Assert.Equal(0, panel.VisibleRowCount);
                Assert.Equal("Original title", new MissionAgentCard(overview.Annotations.Items.Single()).Name);
            }
            finally
            {
                overview.Dispose();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });

    [Fact]
    public void FlyToAgentSessionStartsAFlightCenteredOnTheCard()
        => WorkspaceViewTests.OnSta(() =>
        {
            var (overview, desktop, folder) = Create();
            try
            {
                var card = Card(desktop);
                overview.Annotations!.Put(card);
                bool flightStarted = false;
                overview.WindowNavigationStarted += () => flightStarted = true;

                Assert.True(overview.FlyToAgentSession(card.Id));
                Assert.True(flightStarted);
                Assert.Equal(1.0, overview.ViewCamera.Zoom, 3);
                var center = new CanvasPoint(card.Bounds.X + card.Bounds.Width / 2,
                    card.Bounds.Y + card.Bounds.Height / 2);
                Assert.InRange(Math.Abs(center.X - (overview.ViewCamera.X + 1920 / 2.0)), 0, 6);
                Assert.InRange(Math.Abs(center.Y - (overview.ViewCamera.Y + 1040 / 2.0)), 0, 6);
                Assert.Contains(new CanvasItemId(CanvasItemKind.Annotation, card.Id), overview.Selection.Ids);
            }
            finally
            {
                overview.Dispose();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });

    [Fact]
    public void FlyToAgentSessionRejectsCardsOnOtherDesktopsAndMissingCards()
        => WorkspaceViewTests.OnSta(() =>
        {
            var (overview, _, folder) = Create();
            try
            {
                var elsewhere = Card(Guid.NewGuid());
                overview.Annotations!.Put(elsewhere);
                bool flightStarted = false;
                overview.WindowNavigationStarted += () => flightStarted = true;

                Assert.False(overview.FlyToAgentSession(elsewhere.Id));
                Assert.False(overview.FlyToAgentSession(Guid.NewGuid()));
                Assert.False(flightStarted);
            }
            finally
            {
                overview.Dispose();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
}
