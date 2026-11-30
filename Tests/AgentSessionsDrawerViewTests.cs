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
            Assert.Contains(texts, t => t.Contains("2 agents"));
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

            var rename = buttons.Single(b => AutomationProperties.GetName(b).StartsWith("Rename agent "));
            Assert.Equal("Rename agent Codex card", AutomationProperties.GetName(rename));
            Guid? renamed = null;
            panel.RenameRequested += id => renamed = id;
            rename.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(linked, renamed);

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
            Assert.Contains(texts, t => t.Contains("No agents found"));
        });

    [Fact]
    public void FilterNarrowsRowsWithinTheirProjectsAndClearsBack()
        => WorkspaceViewTests.OnSta(() =>
        {
            var linked = Guid.NewGuid();
            var directory = new AgentSessionDirectory(
            [
                new AgentSessionProject(@"C:\work\Canvas", "Canvas",
                [
                    Entry(linked, "t1", "Codex card", AgentSessionLinkState.Linked),
                    Entry(Guid.NewGuid(), "t2", "Ghost card", AgentSessionLinkState.Orphaned)
                ])
            ]);
            var panel = new AgentSessionsDrawerPanel();
            panel.Update(directory, null, reduceMotion: true);
            panel.Measure(new Size(AgentSessionsDrawerPanel.FullWidth, 620));
            panel.Arrange(new Rect(0, 0, AgentSessionsDrawerPanel.FullWidth, 620));
            panel.UpdateLayout();

            panel.SetFilter("ghost");

            var texts = Descendants(panel).OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Equal(1, panel.VisibleRowCount);
            Assert.Contains("Ghost card", texts);
            Assert.DoesNotContain("Codex card", texts);

            panel.SetFilter("no-such-session");

            texts = Descendants(panel).OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Equal(0, panel.VisibleRowCount);
            Assert.Contains(texts, t => t.Contains("No agent matches"));

            Assert.True(panel.ClearFilter());
            Assert.Equal(2, panel.VisibleRowCount);
            Assert.False(panel.ClearFilter());
        });

    [Fact]
    public void KeyboardCursorWalksVisibleRowsAndFliesToTheLinkedCard()
        => WorkspaceViewTests.OnSta(() =>
        {
            var linked = Guid.NewGuid();
            var directory = new AgentSessionDirectory(
            [
                new AgentSessionProject(@"C:\work\Canvas", "Canvas",
                [
                    Entry(linked, "t1", "Codex card", AgentSessionLinkState.Linked),
                    Entry(Guid.NewGuid(), "t2", "Ghost card", AgentSessionLinkState.Orphaned)
                ])
            ]);
            var panel = new AgentSessionsDrawerPanel();
            panel.Update(directory, null, reduceMotion: true);

            Guid? flown = null;
            panel.FlyRequested += id => flown = id;

            Assert.Equal(-1, panel.FocusedRowIndex);
            // Enter from the filter acts on the first match before the cursor has moved.
            Assert.True(panel.ActivateFocusedRow());
            Assert.Equal(linked, flown);

            Assert.True(panel.MoveFocus(1));
            Assert.Equal(0, panel.FocusedRowIndex);
            Assert.True(panel.MoveFocus(1));
            Assert.Equal(1, panel.FocusedRowIndex);
            Assert.False(panel.MoveFocus(1));
            Assert.True(panel.MoveFocus(-5));
            Assert.Equal(0, panel.FocusedRowIndex);
        });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    [Fact]
    public void SessionlessCardsAreFilterableByRoleTextAndSayTheyHaveNoSession()
        => WorkspaceViewTests.OnSta(() =>
        {
            var card = Guid.NewGuid();
            var directory = new AgentSessionDirectory(
            [
                new AgentSessionProject(@"C:\work\Canvas", "Canvas",
                [
                    new AgentSessionEntry("", "", "Planner", "Codex", "#10B981", @"C:\work\Canvas", "Canvas",
                        null, AgentSessionLinkState.Linked, card, new CanvasRect(100, 100, 280, 140),
                        "Owns the launch plan"),
                    Entry(Guid.NewGuid(), "t2", "Ghost card", AgentSessionLinkState.Orphaned)
                ])
            ]);
            var panel = new AgentSessionsDrawerPanel();
            panel.Update(directory, null, reduceMotion: true);
            panel.Measure(new Size(AgentSessionsDrawerPanel.FullWidth, 620));
            panel.Arrange(new Rect(0, 0, AgentSessionsDrawerPanel.FullWidth, 620));
            panel.UpdateLayout();

            var texts = Descendants(panel).OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains(texts, t => t.Contains("no live session"));

            panel.SetFilter("launch");

            Assert.Equal(1, panel.VisibleRowCount);
            Assert.Contains(Descendants(panel).OfType<TextBlock>(), t => t.Text == "Planner");
        });
}
