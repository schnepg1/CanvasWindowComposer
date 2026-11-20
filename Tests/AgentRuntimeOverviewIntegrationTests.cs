using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.Tests.AgentCableOverviewIntegrationTests;
using static CanvasDesktop.Tests.AgentPlugTrayTestHost;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentRuntimeOverviewIntegrationTests
{
    [Fact]
    [Trait("Category", "NativeRendering")]
    public void ChromeAndInspectorShareDeliveryStateAndOnlyExplicitClicksSend()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var mock = (MockAgentSessionManager)host.Overview.HerdrSessions;
            var view = View(host.Overview, host.Pass);
            var origin = view.LocalToWorld(new(300, 185));
            var card = new CanvasAnnotation(Guid.NewGuid(), host.Desktop, AnnotationKind.Text,
                origin, new(origin.X + 420, origin.Y + 150), Text: "Programmer", AgentTaskId: "task", AgentRole: "codex");
            var note = AgentPlugDockingDocumentTests.Note(host.Desktop, origin.X, origin.Y + 300) with { Text = "New context" };
            mock.Terminals[card.Id] = MockAgentSessionManager.Live(card.Id);
            host.Document.Put(note);
            host.Document.Put(card);
            host.Overview.ShowMissionAgent(new(card));
            var inspector = Assert.IsType<MissionControlWindow>(host.Overview.MissionControl);
            PumpUntil(() => inspector.LaunchButton?.IsEnabled == false);
            var selector = inspector.AgentSelector;
            var directory = inspector.DirectoryInput;
            host.Overview.KnowledgeBrainProvider = new TestBrain();
            card = card with { AgentPlugs = new(Slots:
            [
                new(AgentPlugKind.Context, false, default, note.Id),
                new(AgentPlugKind.KnowledgeBrain, false, default, SelectedBrainId: "notes")
            ]) };
            host.Document.Put(card);
            PumpUntil(() => host.Pass.AgentRuntimeFrame?.ResendRects.ContainsKey(card.Id) == true);
            Assert.Same(selector, inspector.AgentSelector);
            Assert.Same(directory, inspector.DirectoryInput);
            Assert.Equal("Brain notes", inspector.RuntimeView?.Brain.StatusText);
            Assert.Equal(AgentRuntimeView.PendingLabel, inspector.ResendContextButton?.Content);
            Assert.Empty(mock.LiveSends);
            var rect = host.Pass.AgentRuntimeFrame!.ResendRects[card.Id];
            var position = view.DipToLocal(new(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
            // Native Overview and Inspector can both offer the same operation.
            var click = At(position);
            host.Down(click);
            inspector.ResendContextButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            SendPrimaryMouse(host.Pass, 0x203, click);
            host.Up(click);
            PumpUntil(() => inspector.RuntimeView?.Action == AgentContextAction.Hidden);
            Assert.Contains("> New context", Assert.Single(mock.LiveSends).Text);
            Assert.Empty(mock.StartedAgents);
            Assert.False(host.Pass.AnnotationSurface!.HasAnimatedFrameContent);
            Assert.Equal(150, host.Document.Items.Single(item => item.Id == card.Id).Bounds.Height, 5);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Category", "NativeRendering")]
    public void CardAndCompactInspectorStartWithTheLatestCommittedContext(bool useInspector)
    {
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var mock = (MockAgentSessionManager)host.Overview.HerdrSessions;
            var origin = View(host.Overview, host.Pass).LocalToWorld(new(300, 185));
            var role = AgentPlugDockingDocumentTests.Note(host.Desktop, origin.X, origin.Y + 200) with { Text = "Original" };
            var card = new CanvasAnnotation(Guid.NewGuid(), host.Desktop, AnnotationKind.Text, origin,
                new(origin.X + 420, origin.Y + (useInspector ? 55 : 150)), Text: "Agent", AgentTaskId: "task", AgentRole: "codex")
            {
                AgentPrompt = "Run the task",
                AgentPlugs = new(Slots: [new(AgentPlugKind.Role, false, default, role.Id)])
            };
            host.Document.Put(role);
            host.Document.Put(card);
            var stale = new MissionAgentCard(card);
            if (useInspector)
            {
                host.Overview.ShowMissionAgent(stale);
                host.Overview.MissionControl!.AgentSelector!.SelectedIndex = 1;
                host.Overview.MissionControl.DirectoryInput!.Text = System.IO.Path.GetTempPath();
            }
            host.Document.Put(role with { Text = "Current role" });
            if (useInspector)
                host.Overview.MissionControl!.LaunchButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            else
                host.Overview.StartAgentSession(stale);
            PumpUntil(() => !mock.StartedAgents.IsEmpty);
            var start = Assert.Single(mock.StartedAgents);
            Assert.Equal("## [ROLE]\n\n> Current role\n\n## [TASK]\n\n> Run the task", start.Prompt);
            Assert.Equal(useInspector ? "claude" : "codex", start.Agent.Id);
            if (useInspector) Assert.Equal(System.IO.Path.GetTempPath(), start.Folder);
            Assert.Equal("Run the task", host.Document.Items.Single(item => item.Id == card.Id).AgentPrompt);
            Assert.Empty(mock.LiveSends);
        });
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void HitUsesPassCoordinatesAndTopCardWithNegativeOrigin(double dpi)
    {
        var lower = Guid.NewGuid();
        var upper = Guid.NewGuid();
        var view = new CanvasViewTransform(0, 0, 1, new(-1200, 0, 1200, 900), dpi, dpi);
        var layout = AgentCardLayout.FromDip(view.WorldToDip(new(-1000, 50, 420, 150)));
        var spot = layout.ContextResendRect(false, [])!.Value;
        Assert.Equal(layout.TelemetryRect, spot);
        Assert.Null(layout.ContextResendRect(false, [new Rect(spot.X + 5, spot.Y, 50, 50)]));
        Assert.Null(layout.ContextResendRect(true, []));
        Assert.Null(new AgentCardLayout(new Rect(0, 0, 159, 75)).ContextResendRect(false, []));
        var controller = new AgentCardController(() => null, () => Guid.Empty, () => OverviewMode.Zooming,
            () => false, (_, _) => [], _ => null, () => new MockAgentSessionManager());
        var pixel = view.DipToLocal(new(spot.X + 4, spot.Y + 4));
        var pointer = new CanvasPointer(1, pixel, CanvasPointerButton.Left, CanvasModifiers.None, view);
        var frame = new AgentRuntimePass([(lower, layout.Card)], new Dictionary<Guid, AgentRuntimeView>(),
            new Dictionary<Guid, Rect> { [lower] = spot }, null);
        Assert.Equal(lower, controller.HitContextResend(pointer, frame));
        Assert.Null(controller.HitContextResend(pointer, frame with { CardBodies = [(upper, layout.Card), (lower, layout.Card)] }));
    }

    internal static void PumpUntil(Func<bool> completed)
    {
        var timer = Stopwatch.StartNew();
        while (!completed() && timer.Elapsed < TimeSpan.FromSeconds(4))
        {
            System.Windows.Forms.Application.DoEvents();
            Thread.Sleep(5);
        }
        Assert.True(completed(), "The agent runtime did not reach the expected state.");
    }

    private sealed class TestBrain : IKnowledgeBrainProvider
    {
        public KnowledgeBrainDescription Describe(string? selectedBrainId) => new(true, $"Brain {selectedBrainId}");
    }
}
