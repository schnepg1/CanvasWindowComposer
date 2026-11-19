using System;
using System.Collections.Generic;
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
}
