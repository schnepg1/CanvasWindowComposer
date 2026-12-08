using System.Windows;
using System.Windows.Controls;
using CanvasDesktop.Ai.Guidian;

namespace CanvasDesktop.Tests;

public class FocusedTaskPanelTests
{
    [Fact]
    public void ExpandingShowsFocusProgressAndOpenAction()
        => WorkspaceViewTests.OnSta(() =>
        {
            var panel = new FocusedTaskPanel();
            var focus = new GuidianFocus("Task", GuidianFocusKind.Subtask, "Milestone", "Roadmap", "42", "7", "9", 1, 3);
            panel.Update(FocusedTaskState.From(new GuidianSnapshot(GuidianConnectionState.Ready, Focus: focus)));
            panel.UpdateDetails(new GuidianSnapshot(GuidianConnectionState.Ready, Focus: focus));
            var root = Assert.IsType<StackPanel>(panel.Child);
            var toggle = Assert.IsType<Button>(root.Children[0]);
            var details = Assert.IsType<StackPanel>(root.Children[1]);
            Assert.Equal(Visibility.Collapsed, details.Visibility);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Visible, details.Visibility);
            var content = Assert.IsType<TextBlock>(Assert.IsType<ScrollViewer>(details.Children[0]).Content);
            Assert.Contains("Task: Task", content.Text);
            Assert.Contains("Progress: 1 of 3", content.Text);
            bool opened = false;
            panel.OpenGuidian += () => opened = true;
            Assert.IsType<Button>(details.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(opened);
        });
}
