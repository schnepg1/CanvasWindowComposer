using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class AgentSessionsDrawerViewTests
{
    private static AgentSessionEntry Entry(Guid? cardId, string address, string title,
        AgentSessionLinkState link, string projectName = "Canvas")
        => new(address, address, title, "Codex", "#10B981", @"C:\work\" + projectName, projectName,
            "idle", link, cardId, cardId is null ? null : new CanvasRect(100, 100, 280, 140));

    [Fact]
    public void PanelRendersProjectsRowsAndOrphanState()
        => WorkspaceViewTests.OnSta(() =>
        {
            var linked = Guid.NewGuid();
            var orphan = Guid.NewGuid();
            var directory = new AgentSessionDirectory(
            [
                new AgentSessionProject(@"C:\work\Canvas", "Canvas",
                [
                    Entry(linked, "t1", "Codex card", AgentSessionLinkState.Linked),
                    Entry(orphan, "t2", "Ghost card", AgentSessionLinkState.Orphaned)
                ])
            ]);
            var panel = new AgentSessionsDrawerPanel();
            panel.Update(directory, "1 session lost its agent card.", reduceMotion: true);
            panel.Measure(new Size(AgentSessionsDrawerPanel.FullWidth, 620));
            panel.Arrange(new Rect(0, 0, AgentSessionsDrawerPanel.FullWidth, 620));
            panel.UpdateLayout();

            var texts = Descendants(panel).OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains("AGENTS", texts);
            Assert.Contains("Canvas", texts);
            Assert.Contains("Codex card", texts);
            Assert.Contains("Ghost card", texts);
            Assert.Contains("Orphaned", texts);
            Assert.Contains(texts, t => t.Contains("2 live sessions"));
            Assert.Contains(texts, t => t.Contains("1 session lost its agent card"));
        });

    [Fact]
    public void FlyButtonRaisesTheLinkedCardAndOrphanRowsStayDisabled()
        => WorkspaceViewTests.OnSta(() =>
        {
            var linked = Guid.NewGuid();
            var orphan = Guid.NewGuid();
            var directory = new AgentSessionDirectory(
            [
                new AgentSessionProject(@"C:\work\Canvas", "Canvas",
                [
                    Entry(linked, "t1", "Codex card", AgentSessionLinkState.Linked),
                    Entry(orphan, "t2", "Ghost card", AgentSessionLinkState.Orphaned)
                ])
            ]);
            var panel = new AgentSessionsDrawerPanel();
            panel.Update(directory, null, reduceMotion: true);
            panel.Measure(new Size(AgentSessionsDrawerPanel.FullWidth, 620));
            panel.Arrange(new Rect(0, 0, AgentSessionsDrawerPanel.FullWidth, 620));
            panel.UpdateLayout();

            var buttons = Descendants(panel).OfType<Button>().ToArray();
            var linkedButton = buttons.Single(b => AutomationProperties.GetName(b) == "Fly to agent card Codex card");
            var orphanButton = buttons.Single(b => AutomationProperties.GetName(b) == "Fly to agent card Ghost card");
            Assert.True(linkedButton.IsEnabled);
            Assert.False(orphanButton.IsEnabled);

            Guid? flown = null;
            panel.FlyRequested += id => flown = id;
            linkedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            orphanButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(linked, flown);
        });

    [Fact]
    public void EmptyDirectoryExplainsWhatWillAppear()
        => WorkspaceViewTests.OnSta(() =>
        {
            var panel = new AgentSessionsDrawerPanel();
            panel.Update(AgentSessionDirectory.Empty, null, reduceMotion: true);
            panel.Measure(new Size(AgentSessionsDrawerPanel.FullWidth, 620));
            panel.Arrange(new Rect(0, 0, AgentSessionsDrawerPanel.FullWidth, 620));
            panel.UpdateLayout();

            var texts = Descendants(panel).OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains(texts, t => t.Contains("No live agent sessions"));
        });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}