using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using CanvasDesktop;
using CanvasDesktop.CanvasView;
using Xunit;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class AgentTerminalOverlayTests
{
    [Fact]
    public void PlacementMath_TransformsWorldCardBoundsToScreenDrawerPosition()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var profile = herdr.DefaultAgent; // Codex

            var cardBounds = new CanvasRect(100, 200, 280, 340);
            var expectedDrawerWorld = MissionCardLayout.TerminalDrawerRect(cardBounds);

            // Verify world drawer rect math:
            // X: 100 + 10 = 110, Y: 200 + 108 = 308, Width: 280 - 20 = 260
            // Height: 340 - 150 = 190, reserving the card's bottom terminal toggle bar
            Assert.Equal(110, expectedDrawerWorld.X);
            Assert.Equal(308, expectedDrawerWorld.Y);
            Assert.Equal(260, expectedDrawerWorld.Width);
            Assert.Equal(190, expectedDrawerWorld.Height);

            // Transform: camera at (50, 100), zoom 1.5, monitor 1920x1080
            var transform = new CanvasViewTransform(50, 100, 1.5, new CanvasRect(0, 0, 1920, 1080));
            var expectedScreenRect = transform.WorldToScreen(expectedDrawerWorld);

            // Screen coords:
            // Screen X: (110 - 50) * 1.5 = 90
            // Screen Y: (308 - 100) * 1.5 = 312
            // Screen Width: 260 * 1.5 = 390
            // Screen Height: 190 * 1.5 = 285
            Assert.Equal(90, expectedScreenRect.X);
            Assert.Equal(312, expectedScreenRect.Y);
            Assert.Equal(390, expectedScreenRect.Width);
            Assert.Equal(285, expectedScreenRect.Height);

            using var overlay = new AgentTerminalOverlayWindow(herdr, cardId, profile);
            var dpi = new DpiScale(1.0, 1.0);
            var workingArea = new System.Drawing.Rectangle(0, 0, 1920, 1080);

            overlay.UpdatePlacement(transform, cardBounds, dpi, workingArea);

            Assert.Equal(expectedDrawerWorld, overlay.LastDrawerWorld);
            Assert.Equal(expectedScreenRect, overlay.LastScreenRect);
            Assert.Equal(90, overlay.Left);
            Assert.Equal(312, overlay.Top);
            Assert.Equal(390, overlay.Width);
            Assert.Equal(285, overlay.Height);
            Assert.Equal(Visibility.Visible, overlay.Visibility);
            Assert.Equal(1.0, overlay.Opacity);
            Assert.False(overlay.IsBelowLodThreshold);
        });
    }

    [Fact]
    public void PlacementMath_NonIdentityDpi_ScalesCoordinatesProperly()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var profile = herdr.DefaultAgent;

            var cardBounds = new CanvasRect(100, 200, 280, 340);
            var transform = new CanvasViewTransform(50, 100, 1.5, new CanvasRect(0, 0, 1920, 1080));
            var dpi = new DpiScale(1.5, 1.5);
            var workingArea = new System.Drawing.Rectangle(0, 0, 1920, 1080);

            using var overlay = new AgentTerminalOverlayWindow(herdr, cardId, profile);
            overlay.UpdatePlacement(transform, cardBounds, dpi, workingArea);

            // Screen pixels: 90, 312, 390, 285
            // DIPs (divided by 1.5):
            // Left: 90 / 1.5 = 60
            // Top: 312 / 1.5 = 208
            // Width: 390 / 1.5 = 260
            // Height: 285 / 1.5 = 190
            Assert.Equal(60, overlay.Left);
            Assert.Equal(208, overlay.Top);
            Assert.Equal(260, overlay.Width);
            Assert.Equal(190, overlay.Height);
        });
    }

    [Fact]
    public void ChatMode_CreatesChatPaneAndSetModeSwapsPresentations()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            using var overlay = new AgentTerminalOverlayWindow(
                herdr, Guid.NewGuid(), herdr.DefaultAgent, mode: AgentConsoleMode.Chat);

            Assert.Equal(AgentConsoleMode.Chat, overlay.Mode);
            Assert.IsType<AgentChatPane>(overlay.ConsolePane);
            Assert.Equal("Chat Transcript", overlay.StatusText);
            Assert.Equal("Agent Chat (Codex)", overlay.Title);

            AgentConsoleMode? requested = null;
            overlay.ModeChangeRequested += mode => requested = mode;
            overlay.RequestModeChange();
            Assert.Equal(AgentConsoleMode.Terminal, requested);

            overlay.SetMode(AgentConsoleMode.Terminal);

            Assert.Equal(AgentConsoleMode.Terminal, overlay.Mode);
            Assert.IsType<AgentTerminalPane>(overlay.ConsolePane);
            Assert.Equal(">_ Live Terminal Console", overlay.StatusText);
            Assert.Equal("Agent Terminal (Codex)", overlay.Title);
        });
    }

    [Fact]
    public void Placement_SnapsToDevicePixelsAndSkipsUnchangedFrames()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var cardBounds = new CanvasRect(100, 200, 280, 340);
            var dpi = new DpiScale(1.0, 1.0);
            var workingArea = new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var monitor = new CanvasRect(0, 0, 1920, 1080);

            using var overlay = new AgentTerminalOverlayWindow(herdr, cardId, herdr.DefaultAgent);

            // Initial placement writes the HWND geometry exactly once.
            overlay.UpdatePlacement(new CanvasViewTransform(50, 100, 1.5, monitor), cardBounds, dpi, workingArea);
            Assert.Equal(1, overlay.PlacementWrites);

            // A stationary camera must not re-apply geometry (no WebView2 bounds IPC, no re-fit).
            for (int frame = 0; frame < 10; frame++)
                overlay.UpdatePlacement(new CanvasViewTransform(50, 100, 1.5, monitor), cardBounds, dpi, workingArea);
            Assert.Equal(1, overlay.PlacementWrites);

            // Sub-pixel motion snaps to the same device pixel and is therefore skipped too.
            overlay.UpdatePlacement(new CanvasViewTransform(50.1, 100.1, 1.5, monitor), cardBounds, dpi, workingArea);
            Assert.Equal(1, overlay.PlacementWrites);

            // A whole-pixel move is applied once.
            overlay.UpdatePlacement(new CanvasViewTransform(52, 101, 1.5, monitor), cardBounds, dpi, workingArea);
            Assert.Equal(2, overlay.PlacementWrites);
            Assert.Equal(87, overlay.Left);
        });
    }

    [Fact]
    public void LodThreshold_HidesWhenZoomIsBelowMinimum()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var profile = herdr.DefaultAgent;

            var cardBounds = new CanvasRect(100, 200, 280, 340);
            // Zoom = 0.3 (< 0.35 threshold)
            var transform = new CanvasViewTransform(0, 0, 0.3, new CanvasRect(0, 0, 1920, 1080));
            var dpi = new DpiScale(1.0, 1.0);
            var workingArea = new System.Drawing.Rectangle(0, 0, 1920, 1080);

            using var overlay = new AgentTerminalOverlayWindow(herdr, cardId, profile);
            overlay.UpdatePlacement(transform, cardBounds, dpi, workingArea);

            Assert.True(overlay.IsBelowLodThreshold);
            Assert.Equal(Visibility.Hidden, overlay.Visibility);
            Assert.Equal(0.0, overlay.Opacity);
        });
    }

    [Fact]
    public void LodThreshold_HidesWhenScreenHeightDipsIsBelowMinimum()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var profile = herdr.DefaultAgent;

            // Small card height -> drawer height world = 150 - 118 = 32
            // At zoom 0.5, screen height = 32 * 0.5 = 16 DIPs (< 60)
            var cardBounds = new CanvasRect(100, 200, 280, 150);
            var transform = new CanvasViewTransform(0, 0, 0.5, new CanvasRect(0, 0, 1920, 1080));
            var dpi = new DpiScale(1.0, 1.0);
            var workingArea = new System.Drawing.Rectangle(0, 0, 1920, 1080);

            using var overlay = new AgentTerminalOverlayWindow(herdr, cardId, profile);
            overlay.UpdatePlacement(transform, cardBounds, dpi, workingArea);

            Assert.True(overlay.IsBelowLodThreshold);
            Assert.Equal(Visibility.Hidden, overlay.Visibility);
            Assert.Equal(0.0, overlay.Opacity);
        });
    }

    [Fact]
    public void Placement_HidesWhenDrawerIsOutsideWorkingArea()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var profile = herdr.DefaultAgent;

            // Off-screen card
            var cardBounds = new CanvasRect(5000, 5000, 280, 340);
            var transform = new CanvasViewTransform(0, 0, 1.0, new CanvasRect(0, 0, 1920, 1080));
            var dpi = new DpiScale(1.0, 1.0);
            var workingArea = new System.Drawing.Rectangle(0, 0, 1920, 1080);

            using var overlay = new AgentTerminalOverlayWindow(herdr, cardId, profile);
            overlay.UpdatePlacement(transform, cardBounds, dpi, workingArea);

            Assert.Equal(Visibility.Hidden, overlay.Visibility);
            Assert.Equal(0.0, overlay.Opacity);
        });
    }

    [Fact]
    public void OverlayLifecycle_CreationPropertiesAndDisposal()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var claudeProfile = HerdrSessions.FindAgent("claude");

            bool collapsed = false;
            var overlay = new AgentTerminalOverlayWindow(herdr, cardId, claudeProfile, onCollapse: () => collapsed = true);

            try
            {
                Assert.Equal(WindowStyle.None, overlay.WindowStyle);
                // A layered (AllowsTransparency) window cannot composite the WebView2 child HWND
                // and disables hardware acceleration, which is what made the console flicker.
                Assert.False(overlay.AllowsTransparency);
                Assert.False(overlay.Topmost);
                Assert.False(overlay.ShowInTaskbar);
                var background = Assert.IsType<System.Windows.Media.SolidColorBrush>(overlay.Background);
                Assert.Equal(System.Windows.Media.Color.FromRgb(10, 15, 29), background.Color);
                Assert.Equal("Agent Terminal (Claude Code)", overlay.Title);
                Assert.Equal(cardId, overlay.CardId);
                Assert.Equal("claude", overlay.Profile.Id);
                Assert.NotNull(overlay.ConsolePane);
                Assert.Equal(AgentConsoleMode.Terminal, overlay.Mode);
                Assert.Contains(">_ Live Terminal Console", overlay.StatusText);
                Assert.False(collapsed);

                // Trigger collapse action
                overlay.CollapseRequested += () => { };
                overlay.DetachRequested += () => { };
                overlay.ClearRequested += () => { };
            }
            finally
            {
                overlay.Dispose();
            }
        });
    }

    [Fact]
    public void WindowOwnership_Section31_SafeInteropWithoutThrowing()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var profile = herdr.DefaultAgent;

            using var overlay = new AgentTerminalOverlayWindow(herdr, cardId, profile);
            using var ownerForm = new System.Windows.Forms.Form();

            // SetOwner with IntPtr.Zero is a no-op
            overlay.SetOwner(IntPtr.Zero);

            // SetOwner with valid handle does not throw
            overlay.SetOwner(ownerForm.Handle);

            // Safe ownership interop verification: WindowInteropHelper.Owner
            var interop = new WindowInteropHelper(overlay);
            Assert.Equal(ownerForm.Handle, interop.Owner);
        });
    }

    [Fact]
    public void ContextMenu_WatchTerminalForLiveAgentAndToggleConsoleForNonLive()
    {
        var desktop = Guid.NewGuid();
        var cardAnnotation = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
            new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-01", AgentRole: "codex");

        // Non-live menu
        using var notLiveMenu = AgentCardContextMenuBuilder.Build(
            cardAnnotation, isLive: false, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { });
        var notLiveItems = notLiveMenu.Items.OfType<ToolStripMenuItem>().ToArray();
        var notLiveConsoleItem = Assert.Single(notLiveItems, i => i.Text == "Toggle Live Console");
        Assert.Equal("Toggle In-Canvas Console", notLiveConsoleItem.AccessibleName);

        // Live menu
        using var liveMenu = AgentCardContextMenuBuilder.Build(
            cardAnnotation, isLive: true, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { });
        var liveItems = liveMenu.Items.OfType<ToolStripMenuItem>().ToArray();
        var liveConsoleItem = Assert.Single(liveItems, i => i.Text == "Watch Terminal");
        Assert.Equal("Toggle In-Canvas Console", liveConsoleItem.AccessibleName);
    }

    [Fact]
    [Trait("Category","Desktop")]
    public void OverviewManager_ToggleAgentConsoleDrawer_OpensAndClosesActiveTerminalOverlay()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var folder = Path.Combine(Path.GetTempPath(), "overlay_test_" + Guid.NewGuid().ToString("N"));
            var card = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-01", AgentRole: "codex");

            Directory.CreateDirectory(folder);
            try
            {
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false };
                var desktops = new FakeVirtualDesktops { CurrentDesktopId = desktop };
                var wm = new WindowManager(canvas, api, config, input, new FakeClock());

                using var overview = new OverviewManager(canvas, wm, api, input, config);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachAnnotations(desktops, Path.Combine(folder, "annotations.json"));
                overview.TransitionTo(OverviewMode.Zooming);
                overview.Annotations!.Put(card);

                Assert.Empty(overview.ActiveTerminalOverlays);
                Assert.Null(overview.ActiveTerminalOverlay);

                // 1. Expand console drawer (height becomes 340 >= 180) -> opens overlay
                overview.ToggleAgentConsoleDrawer(card.Id);
                var expandedCard = overview.Annotations!.Items.Single(i => i.Id == card.Id);
                Assert.Equal(AgentCardScale.TerminalOpenCardHeight, expandedCard.Bounds.Height);

                Assert.Single(overview.ActiveTerminalOverlays);
                Assert.NotNull(overview.ActiveTerminalOverlay);
                Assert.Equal(card.Id, overview.ActiveTerminalOverlay.CardId);
                // The drawer participates in the shared layer stack instead of fighting for z-order.
                Assert.True(overview.LayerCoordinator.IsRegistered($"AgentTerminal:{card.Id:N}"));

                // 2. Collapse console drawer (height becomes 140 < 180) -> closes and disposes overlay
                overview.ToggleAgentConsoleDrawer(card.Id);
                var collapsedCard = overview.Annotations!.Items.Single(i => i.Id == card.Id);
                Assert.Equal(AgentCardScale.CardHeight, collapsedCard.Bounds.Height);

                Assert.Empty(overview.ActiveTerminalOverlays);
                Assert.Null(overview.ActiveTerminalOverlay);
                Assert.False(overview.LayerCoordinator.IsRegistered($"AgentTerminal:{card.Id:N}"));
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    [Trait("Category","Desktop")]
    public void OverviewManager_CloseMissions_CleansUpAllActiveOverlays()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var folder = Path.Combine(Path.GetTempPath(), "overlay_close_test_" + Guid.NewGuid().ToString("N"));
            var card = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-01", AgentRole: "codex");

            Directory.CreateDirectory(folder);
            try
            {
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false };
                var desktops = new FakeVirtualDesktops { CurrentDesktopId = desktop };
                var wm = new WindowManager(canvas, api, config, input, new FakeClock());

                using var overview = new OverviewManager(canvas, wm, api, input, config);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachAnnotations(desktops, Path.Combine(folder, "annotations.json"));
                overview.TransitionTo(OverviewMode.Zooming);
                overview.Annotations!.Put(card);

                overview.ToggleAgentConsoleDrawer(card.Id);
                Assert.Single(overview.ActiveTerminalOverlays);

                overview.CloseMissions();
                Assert.Empty(overview.ActiveTerminalOverlays);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    [Trait("Category","Desktop")]
    public void OverviewManager_StopAgentSession_WithFoldedOutTerminal_DisconnectsCleanlyWithoutCrashing()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var folder = Path.Combine(Path.GetTempPath(), "overlay_stop_test_" + Guid.NewGuid().ToString("N"));
            var card = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-01", AgentRole: "codex");

            Directory.CreateDirectory(folder);
            try
            {
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false };
                var desktops = new FakeVirtualDesktops { CurrentDesktopId = desktop };
                var wm = new WindowManager(canvas, api, config, input, new FakeClock());

                var mockHerdr = new MockAgentSessionManager();
                using var overview = new OverviewManager(canvas, wm, api, input, config);
                overview.HerdrSessions = mockHerdr;
                overview.AttachAnnotations(desktops, Path.Combine(folder, "annotations.json"));
                overview.TransitionTo(OverviewMode.Zooming);
                overview.Annotations!.Put(card);

                var missionCard = new MissionAgentCard(card);

                // 1. Expand the console drawer to open the active overlay
                overview.ToggleAgentConsoleDrawer(card.Id);
                Assert.Single(overview.ActiveTerminalOverlays);
                var overlay = overview.ActiveTerminalOverlay;
                Assert.NotNull(overlay);

                // 2. Stop the agent session while the terminal is folded out
                overview.StopAgentSession(missionCard);
                AgentRuntimeOverviewIntegrationTests.PumpUntil(() => !mockHerdr.StoppedAgents.IsEmpty);

                // Verify that mockHerdr recorded the stop request and overlay status was safely updated
                Assert.Contains(card.Id, mockHerdr.StoppedAgents);
                Assert.Contains("stopped", overlay.StatusText, StringComparison.OrdinalIgnoreCase);

                // Verify that subsequent placement updates while terminal is stopped do not throw
                overview.UpdateTerminalOverlaysPlacement();
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    public void AgentTerminalPane_DisconnectAndClear_DoesNotThrow()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            using var pane = new AgentTerminalPane(herdr, cardId);

            // Disconnect on fresh pane should not throw and should be idempotent
            pane.Disconnect();
            pane.Disconnect();

            // Clear on fresh pane should not throw
            pane.Clear();
        });
    }

    [Fact]
    public void AgentTerminalOverlayWindow_IsClosing_GuardsWindowOperations()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var cardId = Guid.NewGuid();
            var profile = herdr.DefaultAgent;
            var overlay = new AgentTerminalOverlayWindow(herdr, cardId, profile);

            var transform = new CanvasViewTransform(50, 100, 1.5, new CanvasRect(0, 0, 1920, 1080));
            var cardBounds = new CanvasRect(100, 200, 280, 340);
            var dpi = new DpiScale(1.0, 1.0);
            var workingArea = new System.Drawing.Rectangle(0, 0, 1920, 1080);

            // Verify initial placement works
            overlay.UpdatePlacement(transform, cardBounds, dpi, workingArea);
            Assert.False(overlay.IsClosing);

            // Dispose window (which marks it closing and closes it)
            overlay.Dispose();
            Assert.True(overlay.IsClosing);
            Assert.True(overlay.IsDisposed);

            // Operations while closing/disposed must not throw InvalidOperationException
            overlay.UpdatePlacement(transform, cardBounds, dpi, workingArea);
            overlay.RaiseWithoutActivation();
        });
    }

    [Fact]
    public void HeaderShowsAgentStateAClockAndNamedIconButtons()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            using var overlay = new AgentTerminalOverlayWindow(herdr, Guid.NewGuid(), herdr.DefaultAgent);

            Assert.Equal("Unknown", overlay.StateText.Text);
            Assert.Null(overlay.AgentState);
            // A provider turns the header into live state instead of a hard-coded idle dot.
            var terminal = new HerdrSessions.Terminal("terminal", "live", "working", null);
            overlay.ObservedTerminal = () => terminal;
            Assert.Equal(AgentExecutionState.Working, overlay.AgentState);
            Assert.Equal("Working", overlay.StateText.Text);

            terminal = terminal with { AgentState = "blocked" };
            overlay.RefreshAgentState();
            Assert.Equal(AgentExecutionState.Blocked, overlay.AgentState);

            terminal = terminal with { AgentState = "idle" };
            overlay.RefreshAgentState();
            Assert.Equal(AgentExecutionState.Idle, overlay.AgentState);

            foreach (string? unreported in new[] { null, "unrecognized", "999" })
            {
                terminal = terminal with { AgentState = unreported };
                overlay.RefreshAgentState();
                Assert.Null(overlay.AgentState);
                Assert.Equal("Live", overlay.StateText.Text);
            }

            terminal = terminal with { State = "finished", AgentState = "working" };
            overlay.RefreshAgentState();
            Assert.Null(overlay.AgentState);
            Assert.Equal("Unknown", overlay.StateText.Text);

            overlay.SetAgentState(AgentExecutionState.Working, "Working");
            Assert.Equal(AgentExecutionState.Working, overlay.AgentState);
            Assert.Equal("Working", overlay.StateText.Text);
            Assert.Equal("Agent state: Working",
                System.Windows.Automation.AutomationProperties.GetName(overlay.StateDot));

            // The clock shows local time in HH:mm, and only runs while the overlay is visible.
            var local = DateTimeOffset.Now.Date.AddHours(9).AddMinutes(5);
            Assert.Equal("09:05", AgentTerminalOverlayWindow.FormatClock(local));
            Assert.Contains(":", overlay.ClockText.Text);
            Assert.False(overlay.IsClockRunning);
            Assert.Equal(1, System.Windows.Controls.Grid.GetRow(overlay.StatusTextBlock));
            Assert.Equal(2, System.Windows.Controls.Grid.GetColumnSpan(overlay.StatusTextBlock));
            Assert.Equal(System.Windows.TextWrapping.Wrap, overlay.StatusTextBlock.TextWrapping);

            var buttons = WorkspaceViewTests.Descendants(overlay)
                .OfType<System.Windows.Controls.Button>().ToArray();
            Assert.True(buttons.Length >= 4, $"only {buttons.Length} header buttons were built");
            foreach (var button in buttons)
            {
                Assert.False(string.IsNullOrWhiteSpace(button.ToolTip?.ToString()));
                Assert.False(string.IsNullOrWhiteSpace(
                    System.Windows.Automation.AutomationProperties.GetName(button)));
            }
        });
    }

    [Fact]
    [Trait("Category","Desktop")]
    public void OverviewManager_DockAgentTerminalOverlay_ClosesCompactOverlayWithoutChangingHeight()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var folder = Path.Combine(Path.GetTempPath(), "overlay_dock_test_" + Guid.NewGuid().ToString("N"));
            var card = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new(100, 100), new(380, 140), Text: "Codex", AgentTaskId: "task-01", AgentRole: "codex");

            Directory.CreateDirectory(folder);
            try
            {
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                var config = new FakeAppConfig { EnableStartupIntro = false };
                var desktops = new FakeVirtualDesktops { CurrentDesktopId = desktop };
                var wm = new WindowManager(canvas, api, config, input, new FakeClock());

                using var overview = new OverviewManager(canvas, wm, api, input, config);
                overview.HerdrSessions = new MockAgentSessionManager();
                overview.AttachAnnotations(desktops, Path.Combine(folder, "annotations.json"));
                overview.TransitionTo(OverviewMode.Zooming);
                overview.Annotations!.Put(card);

                overview.OpenAgentTerminalOverlay(card.Id);
                Assert.Single(overview.ActiveTerminalOverlays);
                if (overview.ActiveTerminalOverlay?.ConsolePane is AgentChatPane chat)
                    chat.Composer.Text = "draft before dock";

                double heightBefore = overview.Annotations!.Items.Single(i => i.Id == card.Id).Bounds.Height;
                overview.DockAgentTerminalOverlay(card.Id);

                Assert.Empty(overview.ActiveTerminalOverlays);
                Assert.Null(overview.ActiveTerminalOverlay);
                double heightAfter = overview.Annotations!.Items.Single(i => i.Id == card.Id).Bounds.Height;
                Assert.Equal(heightBefore, heightAfter);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    [Trait("Category","Desktop")]
    public void AgentTerminalOverlayHost_AssignsTheRuntimeStateProvider()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var cardId = Guid.NewGuid();
            var card = new CanvasAnnotation(cardId, Guid.NewGuid(), AnnotationKind.Text,
                new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-01", AgentRole: "codex");
            var terminal = new HerdrSessions.Terminal("terminal", "live", "working", null);

            var host = new AgentTerminalOverlayHost(
                () => new MockAgentSessionManager(),
                new CanvasLayerCoordinator(),
                _ => card,
                () => Array.Empty<OverviewOverlay>(),
                () => new CanvasCamera(0, 0, 1),
                () => false,
                () => false,
                _ => { },
                (_, _) => { },
                observedTerminal: _ => terminal);

            host.Show(cardId);
            var overlay = host.Open[cardId];
            Assert.Equal(AgentExecutionState.Working, overlay.AgentState);
            Assert.Equal("Working", overlay.StateText.Text);

            terminal = terminal with { AgentState = "blocked" };
            overlay.RefreshAgentState();
            Assert.Equal(AgentExecutionState.Blocked, overlay.AgentState);

            host.Close(cardId);
        });
    }

    [Fact]
    public void TerminalAssets_IncludeDarkModeAndCustomScrollHandleStyling()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidateDir = Path.Combine(baseDir, "Assets", "Terminal");
        if (!Directory.Exists(candidateDir))
        {
            candidateDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Assets", "Terminal"));
        }

        Assert.True(Directory.Exists(candidateDir), $"Assets/Terminal directory should exist at {candidateDir}");

        var htmlPath = Path.Combine(candidateDir, "index.html");
        Assert.True(File.Exists(htmlPath), $"index.html should exist at {htmlPath}");
        var htmlContent = File.ReadAllText(htmlPath);
        Assert.Contains("color-scheme", htmlContent, StringComparison.OrdinalIgnoreCase);

        var cssPath = Path.Combine(candidateDir, "terminal.css");
        Assert.True(File.Exists(cssPath), $"terminal.css should exist at {cssPath}");
        var cssContent = File.ReadAllText(cssPath);
        Assert.Contains("::-webkit-scrollbar", cssContent);
        Assert.Contains("::-webkit-scrollbar-thumb", cssContent);
        Assert.Contains("::-webkit-scrollbar-track", cssContent);
        Assert.Contains("scrollbar-width", cssContent);
        Assert.Contains("scrollbar-color", cssContent);
        Assert.Contains("color-scheme: dark", cssContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("overflow-y: auto", cssContent);
    }
}
