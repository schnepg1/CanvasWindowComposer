using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanvasDesktop;
using CanvasDesktop.CanvasView;
using Xunit;

namespace CanvasDesktop.Tests;

public class MissionControlWindowTests
{
    [Fact]
    public void MissionControlWindowInitializesWithDarkFluentStyling()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            try
            {
                Assert.Equal("Mission Control", window.Title);
                Assert.True(window.ExtendsContentIntoTitleBar);
                Assert.NotNull(window.Background);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ShowAgentPopulatesAgentSelectorAndLaunchButtonWithAgentTheming()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            try
            {
                var cardAnnotation = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                    new(100, 100), new(340, 212), Text: "Test Agent", AgentTaskId: "task-01", AgentRole: "Programmer");
                var card = new MissionAgentCard(cardAnnotation);

                window.ShowAgent(null, card, null, "C:\\", _ => true, _ => true, () => { });

                Assert.NotNull(window.AgentSelector);
                Assert.NotNull(window.LaunchButton);

                Assert.Equal(HerdrSessions.SupportedAgents.Count, window.AgentSelector.Items.Count);
                var firstItem = Assert.IsType<ComboBoxItem>(window.AgentSelector.SelectedItem);
                var firstAgent = Assert.IsType<AgentProfile>(firstItem.Tag);
                Assert.Equal("Codex", firstAgent.DisplayName);
                Assert.Equal("Start Codex", window.LaunchButton.Content);

                // Switch to Claude Code (index 1)
                window.AgentSelector.SelectedIndex = 1;
                var claude = HerdrSessions.SupportedAgents.First(a => a.Id == "claude");
                Assert.Equal("Start Claude Code", window.LaunchButton.Content);
                var expectedClaudeColor = (Color)ColorConverter.ConvertFromString(claude.AccentColorHex);
                Assert.Equal(expectedClaudeColor, ((SolidColorBrush)window.LaunchButton.Background).Color);

                // Switch to Gemini CLI (index 2)
                window.AgentSelector.SelectedIndex = 2;
                var gemini = HerdrSessions.SupportedAgents.First(a => a.Id == "gemini");
                Assert.Equal("Start Gemini CLI", window.LaunchButton.Content);
                var expectedGeminiColor = (Color)ColorConverter.ConvertFromString(gemini.AccentColorHex);
                Assert.Equal(expectedGeminiColor, ((SolidColorBrush)window.LaunchButton.Background).Color);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ExpandedChatPaneUsesTheCardWorkingFolderForFileChips()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            string folder = Path.Combine(Path.GetTempPath(), "mc-chat-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var annotation = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                    new(100, 100), new(340, 212), Text: "Test Agent", AgentRole: "codex")
                {
                    AgentConsoleMode = AgentConsoleMode.Chat
                };
                herdr.Terminals[annotation.Id] = MockAgentSessionManager.Live(annotation.Id, folder);

                window.ShowAgent(null, new MissionAgentCard(annotation), null, folder,
                    _ => true, _ => true, () => { });

                window.WatchButton!.RaiseEvent(new RoutedEventArgs(
                    System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                var pane = Assert.IsType<AgentChatPane>(window.TerminalPane);
                Assert.Equal(folder, pane.WorkingFolder);
            }
            finally
            {
                window.Close();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    public void ExpandedChatPaneFollowsTheChatFontScale()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            AgentCardScale.ResetForTests();
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            string folder = Path.Combine(Path.GetTempPath(), "mc-font-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var annotation = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                    new(100, 100), new(340, 212), Text: "Test Agent", AgentRole: "codex")
                {
                    AgentConsoleMode = AgentConsoleMode.Chat
                };
                herdr.Terminals[annotation.Id] = MockAgentSessionManager.Live(annotation.Id, folder);
                AgentCardScale.AdjustChatScale(1);

                window.ShowAgent(null, new MissionAgentCard(annotation), null, folder,
                    _ => true, _ => true, () => { });
                window.WatchButton!.RaiseEvent(new RoutedEventArgs(
                    System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                var chat = Assert.IsType<AgentChatPane>(window.TerminalPane);
                // The getter is initialized from the saved scale in the constructor, so the
                // transcript's rendered size is what proves the pane was scaled on creation.
                Assert.Equal(AgentCardScale.ChatFontSize, chat.Transcript.FontSize, 3);

                // A later size change is pushed into the already-expanded pane.
                AgentCardScale.AdjustChatScale(1);
                window.ApplyFontScale();
                Assert.Equal(AgentCardScale.ChatFontSize, chat.Transcript.FontSize, 3);
            }
            finally
            {
                window.Close();
                AgentCardScale.ResetForTests();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    public void DockedChatPanePublishesItsSummaryToTheCollapsedCard()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            string folder = Path.Combine(Path.GetTempPath(), "mc-summary-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            AgentCardTranscriptSummary? published = null;
            try
            {
                var annotation = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                    new(100, 100), new(340, 212), Text: "Test Agent", AgentRole: "codex")
                {
                    AgentConsoleMode = AgentConsoleMode.Chat
                };
                herdr.Terminals[annotation.Id] = MockAgentSessionManager.Live(annotation.Id, folder);

                window.ShowAgent(null, new MissionAgentCard(annotation), null, folder,
                    _ => true, _ => true, () => { },
                    publishSummary: summary => published = summary);
                window.WatchButton!.RaiseEvent(new RoutedEventArgs(
                    System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                var pane = Assert.IsType<AgentChatPane>(window.TerminalPane);
                pane.Source.Engine.NoteSentPrompt("q");
                pane.Source.Engine.Feed("line one\nline two\n");
                pane.Refresh();

                Assert.NotNull(published);
                Assert.Equal("line two", published!.LastLine);
            }
            finally
            {
                window.Close();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    public void ExpandedChatPaneReadsTheFolderFieldWhenAPathIsResolved()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            string first = Path.Combine(Path.GetTempPath(), "mc-live-" + Guid.NewGuid().ToString("N"));
            string second = Path.Combine(Path.GetTempPath(), "mc-live-" + Guid.NewGuid().ToString("N"));
            foreach (var folder in new[] { first, second })
            {
                Directory.CreateDirectory(Path.Combine(folder, "src"));
                File.WriteAllText(Path.Combine(folder, "src", "App.cs"), "class App {}");
            }
            try
            {
                var annotation = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                    new(100, 100), new(340, 212), Text: "Test Agent", AgentRole: "codex")
                {
                    AgentConsoleMode = AgentConsoleMode.Chat
                };
                herdr.Terminals[annotation.Id] = MockAgentSessionManager.Live(annotation.Id, first);

                window.ShowAgent(null, new MissionAgentCard(annotation), null, first,
                    _ => true, _ => true, () => { });
                window.WatchButton!.RaiseEvent(new RoutedEventArgs(
                    System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                var pane = Assert.IsType<AgentChatPane>(window.TerminalPane);

                Assert.Equal(Path.Combine(first, "src", "App.cs"), pane.ResolveFilePath("src/App.cs"));
                // A folder typed after the pane was created must be the one the chips use.
                window.DirectoryInput!.Text = second;
                Assert.Equal(Path.Combine(second, "src", "App.cs"), pane.ResolveFilePath("src/App.cs"));
            }
            finally
            {
                window.Close();
                foreach (var folder in new[] { first, second })
                    if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    public void RuntimeUpdatesKeepTheSelectedProfileAndUncommittedFolder()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            try
            {
                var card = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text, new(10, 10), new(250, 130),
                    Text: "Agent", AgentTaskId: "task", AgentRole: "codex");
                window.ShowAgent(null, new(card), null, @"C:\", _ => true, _ => true, () => { });
                var selector = window.AgentSelector!;
                selector.SelectedIndex = 2;
                window.DirectoryInput!.Text = @"C:\chosen";
                var brain = new KnowledgeBrainDescription(true, "Local notes");
                var model = new AgentRuntimeView(new(), brain, AgentContextAction.Pending, null, false);
                window.UpdateAgentRuntime(model);
                Assert.True(window.ResendContextButton!.IsEnabled);
                window.UpdateAgentRuntime(model with { Action = AgentContextAction.Sending });
                window.UpdateObservedTerminal(MockAgentSessionManager.Live(card.Id, @"C:\terminal"), true);
                Assert.False(window.ResendContextButton.IsEnabled);
                Assert.Equal("Wird gesendet …", window.ResendContextButton.Content);
                Assert.Same(selector, window.AgentSelector);
                Assert.Equal(2, selector.SelectedIndex);
                Assert.Equal(@"C:\chosen", window.DirectoryInput.Text);
                Assert.Contains("Local notes", window.RuntimeView!.PlugSummary);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ShowMissionAndShowMissionsRenderFluentCardsWithoutError()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            try
            {
                var zone = new ZoneView(Guid.NewGuid(), "AI Mission Control: Alpha",
                    "#3B82F6", new WorldRect { X = 0, Y = 0, W = 500, H = 500 }) { AgentTaskId = "task-alpha" };

                window.ShowMissions([zone], _ => true, _ => { }, _ => { });

                var cardAnnotation = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                    new(100, 100), new(340, 212), Text: "Coder", AgentTaskId: "task-alpha", AgentRole: "Programmer");
                var card = new MissionAgentCard(cardAnnotation);

                window.ShowMission(zone, [card], _ => { }, _ => true, _ => true);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ShowMissionsRendersDeleteButtonAndInvokesCallback()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            try
            {
                var zone = new ZoneView(Guid.NewGuid(), "AI Mission Control: Beta",
                    "#3B82F6", new WorldRect { X = 0, Y = 0, W = 500, H = 500 }) { AgentTaskId = "task-beta" };
                ZoneView? deletedMission = null;

                window.ShowMissions([zone], _ => true, _ => { }, _ => { }, m =>
                {
                    deletedMission = m;
                    return true;
                });

                var deleteButton = WorkspaceViewTests.Descendants(window)
                    .OfType<Wpf.Ui.Controls.Button>()
                    .Single(b => Equals(b.Content, "Delete"));

                deleteButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                Assert.Same(zone, deletedMission);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ShowMissionRendersDeleteMissionAndBackButton()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            try
            {
                var zone = new ZoneView(Guid.NewGuid(), "AI Mission Control: Gamma",
                    "#3B82F6", new WorldRect { X = 0, Y = 0, W = 500, H = 500 }) { AgentTaskId = "task-gamma" };
                bool deleteMissionCalled = false;
                bool backCalled = false;

                window.ShowMission(zone, [], _ => { }, _ => true, _ => true,
                    deleteMission: () =>
                    {
                        deleteMissionCalled = true;
                        return true;
                    },
                    backToMissions: () =>
                    {
                        backCalled = true;
                    });

                var buttons = WorkspaceViewTests.Descendants(window)
                    .OfType<Wpf.Ui.Controls.Button>()
                    .ToArray();

                var deleteMissionButton = buttons.Single(b => Equals(b.Content, "Delete mission"));
                var backButton = buttons.Single(b => Equals(b.Content, "All Missions"));

                deleteMissionButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(deleteMissionCalled);

                backButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(backCalled);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ShowMissionRendersDeleteAgentButton()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            try
            {
                var zone = new ZoneView(Guid.NewGuid(), "AI Mission Control: Delta",
                    "#3B82F6", new WorldRect { X = 0, Y = 0, W = 500, H = 500 }) { AgentTaskId = "task-delta" };
                var cardAnnotation = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                    new(100, 100), new(340, 212), Text: "AgentDelta", AgentTaskId: "task-delta", AgentRole: "Programmer");
                var card = new MissionAgentCard(cardAnnotation);

                MissionAgentCard? deletedCard = null;

                window.ShowMission(zone, [card], _ => { }, _ => true, _ => true,
                    deleteAgent: c =>
                    {
                        deletedCard = c;
                        return true;
                    });

                var deleteAgentButton = WorkspaceViewTests.Descendants(window)
                    .OfType<Wpf.Ui.Controls.Button>()
                    .Single(b => Equals(b.Content, "Delete"));

                deleteAgentButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                Assert.NotNull(deletedCard);
                Assert.Equal(card.Id, deletedCard.Id);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ClosingWindowDoesNotCancelInFlightStartOrContextResend()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var herdr = new MockAgentSessionManager();
            var window = new MissionControlWindow(IntPtr.Zero, herdr);
            var startGate = new TaskCompletionSource<AgentRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resendGate = new TaskCompletionSource<AgentRuntimeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken? startToken = null;
            CancellationToken? resendToken = null;

            var card = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                new(10, 10), new(250, 130), Text: "Agent", AgentTaskId: "task", AgentRole: "codex");
            window.ShowAgent(null, new(card), null, @"C:\", _ => true, _ => true, () => { },
                (_, _, token) => { startToken = token; return startGate.Task; },
                token => { resendToken = token; return resendGate.Task; });
            window.UpdateAgentRuntime(new(new(), new(false, "Unavailable"), AgentContextAction.Pending, null, false));

            window.LaunchButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            window.ResendContextButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

            window.Close();

            Assert.NotNull(startToken);
            Assert.NotNull(resendToken);
            Assert.False(startToken!.Value.IsCancellationRequested);
            Assert.False(resendToken!.Value.IsCancellationRequested);

            startGate.SetResult(new(AgentDeliveryResult.Accepted));
            resendGate.SetResult(new(AgentDeliveryResult.Accepted));
        });
    }
}
