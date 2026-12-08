using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class ZoneWorkspaceViewTests
{
    [Fact]
    public void NestedProjectsAppearUnderParentAndSearchRetainsAncestors()
    {
        OnSta(() =>
        {
            var document = Document(); var parent = document.Zones[0]; var child = document.Zones[1];
            child.Bounds = new WorldRect { X = 100, Y = 100, W = 1200, H = 900 };
            using var rig = new WorkspaceHarness(document); rig.Workspace.Start();
            using var navigation = new ZoneNavigation(rig.Workspace.Zones, rig.Workspace, _ => { }, () => { });
            var window = new ZoneWorkspaceWindow(rig.Workspace.Zones, navigation, () => { }, () => null);
            try
            {
                var tree = Descendants(window).OfType<TreeView>().Single();
                var root = Assert.Single(tree.Items.Cast<TreeViewItem>());
                Assert.Equal(2, root.Items.Count); // One saved member and one sub-project.
                var filter = Search(window);
                filter.Text = child.Name;
                root = Assert.Single(tree.Items.Cast<TreeViewItem>());
                Assert.True(root.IsExpanded);
                var nested = Assert.Single(root.Items.Cast<TreeViewItem>());
                Assert.Contains(Descendants(nested).OfType<TextBlock>(), t => t.Text == child.Name);
                var result = navigation.Read(child.Name);
                Assert.Equal(parent.Id, result.Single(e => e.Area.Id == child.Id).Area.ParentId);
                Assert.Equal(2, result.Count);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void SearchAutoExpandsMemberMatchesAndEmptySearchRestoresExpansion()
    {
        OnSta(() =>
        {
            using var rig = new WorkspaceHarness(Document()); rig.Workspace.Start();
            using var navigation = new ZoneNavigation(rig.Workspace.Zones, rig.Workspace, _ => { }, () => { });
            var window = new ZoneWorkspaceWindow(rig.Workspace.Zones, navigation, () => { }, () => null);
            try
            {
                var tree = Descendants(window).OfType<TreeView>().Single();
                var filter = Search(window);
                Assert.Equal(2, tree.Items.Count);
                var website = (TreeViewItem)tree.Items[1]; website.IsExpanded = true;
                filter.Text = "reference";
                var match = Assert.Single(tree.Items.Cast<TreeViewItem>());
                Assert.True(match.IsExpanded); Assert.Single(match.Items.Cast<TreeViewItem>());
                filter.Text = "nothing here";
                Assert.Empty(tree.Items);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), t => t.Text.StartsWith("No matching"));
                filter.Clear();
                Assert.Equal(2, tree.Items.Count); Assert.True(((TreeViewItem)tree.Items[1]).IsExpanded);
                Assert.False(((TreeViewItem)tree.Items[0]).IsExpanded);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void RefreshRetainsMemberSelectionAndUnchangedTicksReuseTreeRows()
    {
        OnSta(() =>
        {
            var document = Document(); var item = document.Items[0];
            using var rig = new WorkspaceHarness(document); rig.Workspace.Start();
            using var navigation = new ZoneNavigation(rig.Workspace.Zones, rig.Workspace, _ => { }, () => { });
            var window = new ZoneWorkspaceWindow(rig.Workspace.Zones, navigation, () => { }, () => null);
            try
            {
                var tree = Descendants(window).OfType<TreeView>().Single();
                var area = (TreeViewItem)tree.Items[1]; area.IsExpanded = true;
                var member = (TreeViewItem)area.Items[0]; member.IsSelected = true;
                rig.Clock.Advance(2000); rig.Workspace.Tick();
                Assert.Same(area, tree.Items[1]); Assert.Same(member, tree.SelectedItem);
                rig.Workspace.SetName(item.Id, "Renamed reference");
                var rebuilt = (TreeViewItem)tree.Items[1]; Assert.NotSame(area, rebuilt);
                Assert.True(rebuilt.IsExpanded); Assert.Same(rebuilt.Items[0], tree.SelectedItem);
                var buttons = Descendants(window).OfType<Button>().ToArray();
                var reopen = buttons.Single(b => Equals(b.Content, "Reopen member"));
                Assert.True(reopen.IsEnabled);
                reopen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(item.Id, Assert.Single(rig.Launcher.Opened));
                Assert.False(Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Opening…")).IsEnabled);
            }
            finally { window.Close(); }
            int oldCount = Descendants(window).OfType<TreeView>().Single().Items.Count;
            rig.Workspace.Zones.Remove(document.Zones[0].Id);
            Assert.Equal(oldCount, Descendants(window).OfType<TreeView>().Single().Items.Count);
        });
    }

    [Fact]
    public void DesktopChangeClearsRowsAndDisablesActionsWithoutOpeningAnything()
    {
        OnSta(() =>
        {
            using var rig = new WorkspaceHarness(Document()); rig.Workspace.Start();
            using var navigation = new ZoneNavigation(rig.Workspace.Zones, rig.Workspace, _ => { }, () => { });
            var window = new ZoneWorkspaceWindow(rig.Workspace.Zones, navigation, () => { }, () => null);
            try
            {
                rig.Desktops.SwitchTo(Guid.NewGuid()); rig.Desktops.SwitchTo(Guid.NewGuid());
                Assert.Empty(Descendants(window).OfType<TreeView>().Single().Items);
                var buttons = Descendants(window).OfType<Button>().ToArray();
                Assert.False(buttons.Single(b => Equals(b.Content, "Jump to area")).IsEnabled);
                Assert.False(buttons.Single(b => Equals(b.Content, "Save changes")).IsEnabled);
                Assert.False(buttons.Single(b => Equals(b.Content, "Remove area")).IsEnabled);
                Assert.Empty(rig.Launcher.Opened);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void DeleteAreaDialogHasBothChoicesAndDefaultsToBorderOnly()
    {
        OnSta(() =>
        {
            var zone = new WorkspaceZone { Name = "Alpha Project", Bounds = new WorldRect { W = 400, H = 300 } };
            var dialog = WorkspaceInteractionDialogs.CreateDeleteAreaDialog(IntPtr.Zero, zone.Name, out var getResult);
            try
            {
                var radios = Descendants(dialog).OfType<RadioButton>().ToArray();
                Assert.Equal(2, radios.Length);
                var borderOnly = radios.Single(r => System.Windows.Automation.AutomationProperties.GetName(r) == "Delete zone border only");
                var everything = radios.Single(r => System.Windows.Automation.AutomationProperties.GetName(r) == "Delete everything in the zone");
                Assert.True(borderOnly.IsChecked);
                Assert.False(everything.IsChecked);
                Assert.Equal(ZoneDeleteMode.BorderOnly, getResult());
                Assert.All(radios, radio => Assert.Contains(Descendants(radio).OfType<TextBlock>(),
                    text => text.Text.Contains("project board") && text.Text.Contains("tasks")));

                everything.IsChecked = true;
                Assert.Equal(ZoneDeleteMode.Everything, getResult());

                var buttons = Descendants(dialog).OfType<Button>().ToArray();
                Assert.Contains(buttons, b => Equals(b.Content, "Delete"));
                Assert.Contains(buttons, b => Equals(b.Content, "Cancel"));
            }
            finally
            {
                dialog.Close();
            }
        });
    }

    [Fact]
    public void ColorSwatchesMarkInitialAndChangedSelection()
    {
        OnSta(() =>
        {
            using var rig = new WorkspaceHarness(Document()); rig.Workspace.Start();
            using var navigation = new ZoneNavigation(rig.Workspace.Zones, rig.Workspace, _ => { }, () => { });
            var window = new ZoneWorkspaceWindow(rig.Workspace.Zones, navigation, () => { }, () => null);
            try
            {
                var swatches = Descendants(window).OfType<Button>()
                    .Where(b => b.Tag is string tag && tag.StartsWith("#")).ToArray();
                var initial = swatches.Single(b => Equals(b.Tag, "#60A5FA"));
                var changed = swatches.Single(b => Equals(b.Tag, "#A78BFA"));
                Assert.Equal("\u2713", initial.Content);
                Assert.Null(changed.Content);
                changed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(initial.Content);
                Assert.Equal("\u2713", changed.Content);
                var color = Descendants(window).OfType<TextBox>().Single(t => t.Name == "AreaColor");
                color.Text = "#abcdef";
                Assert.All(swatches, swatch => Assert.Null(swatch.Content));
                color.Text = "#60a5fa";
                Assert.Equal("\u2713", initial.Content);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("Website")]
    [InlineData("")]
    [InlineData("reference")]
    public void SaveUsesCanonicalNameAndRestoresSelectedProject(string query)
    {
        OnSta(() =>
        {
            var document = Document();
            // A duplicate name and nested project exercise ID-based restoration.
            document.Zones[1].Name = "Renamed";
            document.Zones[0].Bounds = new WorldRect { X = 100, Y = 100, W = 600, H = 500 };
            document.Zones[1].Bounds = new WorldRect { W = 1800, H = 1200 };
            using var rig = new WorkspaceHarness(document); rig.Workspace.Start();
            using var navigation = new ZoneNavigation(rig.Workspace.Zones, rig.Workspace, _ => { }, () => { });
            var window = new ZoneWorkspaceWindow(rig.Workspace.Zones, navigation, () => { }, () => null);
            try
            {
                Search(window).Text = query;
                window.Select(document.Zones[0].Id);
                Descendants(window).OfType<TextBox>().Single(t => t.Name == "AreaName").Text = "  Renamed  ";
                Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save changes"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("Renamed", Search(window).Text);
                var selected = (TreeViewItem)Descendants(window).OfType<TreeView>().Single().SelectedItem;
                Assert.Contains(Descendants(selected).OfType<TextBlock>(), t => t.Text == "Renamed");
                // Selection remains the child, not the duplicate-named parent.
                Assert.IsType<TreeViewItem>(ItemsControl.ItemsControlFromItemContainer(selected));
                Assert.Equal(document.Zones[0].Id, rig.Workspace.Zones.Items.Single(z => z.Id == document.Zones[0].Id).Id);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedSaveKeepsSearchAndShowsFailure(bool persistenceFailure)
    {
        OnSta(() =>
        {
            using var rig = new WorkspaceHarness(Document()); rig.Workspace.Start();
            using var navigation = new ZoneNavigation(rig.Workspace.Zones, rig.Workspace, _ => { }, () => { });
            var window = new ZoneWorkspaceWindow(rig.Workspace.Zones, navigation, () => { }, () => null);
            try
            {
                Search(window).Text = "Website";
                Descendants(window).OfType<TextBox>().Single(t => t.Name == "AreaName").Text = persistenceFailure ? "New name" : " ";
                if (persistenceFailure) rig.Store.SaveError = new IOException("save failed");
                Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save changes"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("Website", Search(window).Text);
                Assert.DoesNotContain(Descendants(window).OfType<TextBlock>(), t => t.Text == "Changes saved.");
                Assert.Contains(Descendants(window).OfType<TextBlock>(), t => t.Text.Contains(persistenceFailure ? "saving failed" : "Enter an area name"));
            }
            finally { rig.Store.SaveError = null; window.Close(); }
        });
    }

    private static TextBox Search(DependencyObject window) =>
        Descendants(window).OfType<TextBox>().Single(t => t.Name == "ProjectSearch");

    private static WorkspaceDocument Document()
    {
        var item = new WorkspaceItem { Title = "Reference", ExecutablePath = @"C:\Apps\Editor.exe",
            Bounds = new WorldRect { X = 100, Y = 200, W = 800, H = 600 } };
        return new WorkspaceDocument { Items = new() { item }, Zones = new()
        {
            new WorkspaceZone { Name = "Website", Bounds = new WorldRect { W = 1800, H = 1200 }, ItemIds = new() { item.Id } },
            new WorkspaceZone { Name = "Empty research", Bounds = new WorldRect { X = 3000, W = 1200, H = 900 } }
        } };
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        { yield return child; foreach (var descendant in Descendants(child)) yield return descendant; }
    }
    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "Projects window verification did not finish.");
        if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
