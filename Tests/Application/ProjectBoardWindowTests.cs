using System.Windows;
using System.Windows.Controls;

namespace CanvasDesktop.Tests;

public class ProjectBoardWindowTests
{
    [Fact]
    [Trait("Category", "Desktop")]
    public void RepeatedMovesKeepKeyboardFocusOnTheRecreatedTaskButton()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            harness.AddBoard(project, Enumerable.Range(0, 12).Select(i => KanbanTestData.Task($"Item {i}")).ToArray());
            var window = new ProjectBoardWindow(harness.Zones, harness.Service, project.Id);
            try
            {
                window.Show();
                window.UpdateLayout();
                var id = harness.Service.GetBoard(project.Id)!.Tasks[0].Id;
                Button Card() => Control<Button>(window, "TaskCard_" + id.ToString("N"));
                Assert.True(Card().Focus());
                foreach (int direction in new[] { 1, 1, -1 })
                {
                    var previous = Card();
                    window.MoveWithinColumn(id, direction);
                    Assert.NotSame(previous, Card());
                    Assert.True(Card().IsKeyboardFocused);
                }
                Assert.Equal(id, harness.Service.GetBoard(project.Id)!.Tasks[1].Id);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void KeyboardOrderingRefreshesCardsAndHonorsEdgesAndRunningLock()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var running = KanbanTestData.Task("Running", KanbanTaskStatus.Running);
            harness.AddBoard(project, KanbanTestData.Task("One"), KanbanTestData.Task("Two"), running);
            var window = new ProjectBoardWindow(harness.Zones, harness.Service, project.Id);
            Guid[] Order() => Descendants(Column(window, KanbanTaskStatus.Backlog)).OfType<Button>()
                .Select(button => (Guid)button.Tag).ToArray();
            try
            {
                var before = Order();
                window.MoveWithinColumn(before[0], -1);
                window.MoveWithinColumn(before[1], 1);
                window.MoveWithinColumn(running.Id, -1);
                Assert.Equal(0, harness.Saves);
                window.MoveWithinColumn(before[0], 1);
                Assert.Equal(before.Reverse(), Order());
                window.MoveWithinColumn(before[0], -1);
                Assert.Equal(before, Order());
                Assert.Equal(2, harness.Saves);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ColumnsGroupAndSortCardsAndArchivedVisibilityIsExplicit()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var early = KanbanTestData.Task("Early");
            early.CreatedAtUtc = early.UpdatedAtUtc = KanbanTestData.Utc.AddHours(-1);
            var late = KanbanTestData.Task("Late");
            var running = KanbanTestData.Task("Running card", KanbanTaskStatus.Running);
            var archived = KanbanTestData.Task("Archived card", KanbanTaskStatus.Archived);
            harness.AddBoard(project, late, running, archived, early);
            var window = new ProjectBoardWindow(harness.Zones, harness.Service, project.Id);
            try
            {
                Assert.Equal(6, ColumnBorders(window).Count());
                var backlog = Column(window, KanbanTaskStatus.Backlog);
                Assert.Equal(new[] { early.Id, late.Id }, Descendants(backlog).OfType<Button>().Select(button => (Guid)button.Tag));
                Assert.DoesNotContain(ColumnBorders(window), border => border.Name == "KanbanColumn_Archived");
                var runningCard = Descendants(Column(window, KanbanTaskStatus.Running)).OfType<Button>().Single();
                Assert.Contains("read-only", System.Windows.Automation.AutomationProperties.GetName(runningCard));
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("Canvas does not start agents"));

                var toggle = Descendants(window).OfType<CheckBox>().Single(box => box.Name == "ShowArchived");
                toggle.IsChecked = true;
                Assert.Equal(7, ColumnBorders(window).Count());
                Assert.Equal(archived.Id, (Guid)Descendants(Column(window, KanbanTaskStatus.Archived)).OfType<Button>().Single().Tag);
                toggle.IsChecked = false;
                Assert.DoesNotContain(ColumnBorders(window), border => border.Name == "KanbanColumn_Archived");
            }
            finally { window.Close(); }
        });

    [Fact]
    public void EmptyProjectHasUsefulColumnsWithoutCreatingOrSavingBoard()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var window = new ProjectBoardWindow(harness.Zones, harness.Service, project.Id);
            try
            {
                Assert.Empty(harness.Document.KanbanBoards);
                Assert.Equal(0, harness.Saves);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text == "No tasks in this column.");
                Assert.Contains(Descendants(Column(window, KanbanTaskStatus.Running)).OfType<TextBlock>(),
                    text => text.Text == "Reserved for agent execution in a later phase.");
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.StartsWith("0 active tasks"));
            }
            finally { window.Close(); }
        });

    [Fact]
    public void RemovedProjectBecomesReadOnlyAndCannotUseStaleProjectId()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            harness.Service.CreateTask(project.Id, Draft("Task"), out _);
            var window = new ProjectBoardWindow(harness.Zones, harness.Service, project.Id);
            try
            {
                Assert.True(harness.Zones.Remove(project.Id));
                Assert.False(Descendants(window).OfType<Button>().Single(button => button.Name == "NewTask").IsEnabled);
                Assert.Contains(Descendants(window).OfType<TextBlock>(), text => text.Text.Contains("board is read-only"));
                Assert.Equal(KanbanError.ProjectNotFound, harness.Service.CreateTask(project.Id, Draft("Stale"), out _).Error);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ProjectsEntryPassesStableIdWithoutFolderAndRejectsMissionOrTemporaryAreas()
        => WorkspaceViewTests.OnSta(() =>
        {
            var document = new WorkspaceDocument();
            var regular = new WorkspaceZone { Name = "Regular", Bounds = new WorldRect { W = 800, H = 600 } };
            var mission = new WorkspaceZone { Name = "Mission", AgentTaskId = "mission", Bounds = new WorldRect { X = 1000, W = 800, H = 600 } };
            var temporary = new WorkspaceZone { Name = "Temporary", IsTemporaryArea = true, Bounds = new WorldRect { X = 2000, W = 800, H = 600 } };
            document.Zones.AddRange(new[] { regular, mission, temporary });
            using var rig = new WorkspaceHarness(document);
            rig.Workspace.Start();
            using var navigation = new ZoneNavigation(rig.Workspace.Zones, rig.Workspace, _ => { }, () => { });
            Guid? opened = null;
            var window = new ZoneWorkspaceWindow(rig.Workspace.Zones, navigation, () => { }, () => null,
                openBoard: id => opened = id);
            try
            {
                Assert.Null(regular.ProjectFolderPath);
                window.Select(regular.Id);
                var button = Descendants(window).OfType<Button>().Single(candidate => candidate.Name == "OpenProjectBoard");
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(regular.Id, opened);
                foreach (var ineligible in new[] { mission, temporary })
                {
                    window.Select(ineligible.Id);
                    Assert.False(button.IsEnabled);
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public void EditorCreatesExactlyOneTaskThroughCommands()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var editor = new ProjectTaskEditorWindow(harness.Service, project.Id, null);
            bool closed = false;
            editor.Closed += (_, _) => closed = true;
            try
            {
                Control<TextBox>(editor, "TaskTitle").Text = "  New task  ";
                Control<TextBox>(editor, "TaskDescription").Text = "Details";
                Click(editor, "Save");
                Assert.True(editor.LastResult!.Success, editor.LastResult.Message);
                Assert.True(closed);
                Assert.Equal(editor.CreatedTaskId, Assert.Single(harness.Document.KanbanBoards[0].Tasks).Id);
                Assert.Equal("New task", harness.Document.KanbanBoards[0].Tasks[0].Title);
                Assert.Equal(1, harness.Saves);
            }
            finally { if (!closed) editor.Close(); }
        });

    [Fact]
    public void EditorAppliesLegalReadyToReviewTransition()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var task = KanbanTestData.Task("External work", KanbanTaskStatus.Ready);
            var board = harness.AddBoard(project, task);
            var editor = Editor(harness, project, board, task.Id);
            bool closed = false;
            editor.Closed += (_, _) => closed = true;
            try
            {
                SelectStatus(editor, KanbanTaskStatus.Review);
                Click(editor, "Save");
                Assert.True(editor.LastResult!.Success, editor.LastResult.Message);
                Assert.True(closed);
                Assert.Equal(KanbanTaskStatus.Review, task.Status);
            }
            finally { if (!closed) editor.Close(); }
        });

    [Fact]
    public void DependencyCycleFailureKeepsEditorOpenDirtyAndAggregateUnchanged()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var a = KanbanTestData.Task("A");
            var b = KanbanTestData.Task("B", dependencies: new[] { a.Id });
            var board = harness.AddBoard(project, a, b);
            var editor = Editor(harness, project, board, a.Id);
            bool closed = false;
            editor.Closed += (_, _) => closed = true;
            try
            {
                Control<TextBox>(editor, "TaskTitle").Text = "A dirty";
                Descendants(editor).OfType<CheckBox>().Single(box => Equals(box.Tag, b.Id)).IsChecked = true;
                Click(editor, "Save");
                Assert.Equal(KanbanError.DependencyCycle, editor.LastResult!.Error);
                Assert.False(closed);
                Assert.Equal("A dirty", Control<TextBox>(editor, "TaskTitle").Text);
                Assert.Equal("A", a.Title);
                Assert.Empty(a.DependencyIds);
                Assert.Contains("cycle", Control<TextBlock>(editor, "TaskEditorMessage").Text);
            }
            finally { if (!closed) editor.Close(); }
        });

    [Fact]
    public void NotReadyFailureKeepsStatusAndShowsReason()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var prerequisite = KanbanTestData.Task("Prerequisite");
            var dependent = KanbanTestData.Task("Dependent", dependencies: new[] { prerequisite.Id });
            var board = harness.AddBoard(project, dependent, prerequisite);
            var editor = Editor(harness, project, board, dependent.Id);
            try
            {
                SelectStatus(editor, KanbanTaskStatus.Ready);
                Click(editor, "Save");
                Assert.Equal(KanbanError.DependenciesNotReady, editor.LastResult!.Error);
                Assert.Equal(KanbanTaskStatus.Backlog, dependent.Status);
                Assert.Contains("must be Done", Control<TextBlock>(editor, "TaskEditorMessage").Text);
            }
            finally { editor.Close(); }
        });

    [Fact]
    public void ReferencedDeleteRequiresNamedConfirmationAndSuggestsArchive()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var prerequisite = KanbanTestData.Task("Prerequisite");
            var dependent = KanbanTestData.Task("Dependent", dependencies: new[] { prerequisite.Id });
            var board = harness.AddBoard(project, prerequisite, dependent);
            var editor = Editor(harness, project, board, prerequisite.Id);
            string? confirmationTitle = null;
            editor.ConfirmDelete = title => { confirmationTitle = title; return true; };
            bool closed = false;
            editor.Closed += (_, _) => closed = true;
            try
            {
                Click(editor, "Delete");
                Assert.Equal(prerequisite.Title, confirmationTitle);
                Assert.Equal(KanbanError.TaskReferenced, editor.LastResult!.Error);
                Assert.False(closed);
                Assert.Contains("Archive", Control<TextBlock>(editor, "TaskEditorMessage").Text);
                Assert.Contains(harness.Document.KanbanBoards[0].Tasks, task => task.Id == prerequisite.Id);
            }
            finally { if (!closed) editor.Close(); }
        });

    [Fact]
    public void RunningTaskEditorIsEntirelyReadOnly()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            var running = KanbanTestData.Task("Running", KanbanTaskStatus.Running);
            var other = KanbanTestData.Task("Other");
            var board = harness.AddBoard(project, running, other);
            var editor = Editor(harness, project, board, running.Id);
            try
            {
                Assert.True(Control<TextBox>(editor, "TaskTitle").IsReadOnly);
                Assert.True(Control<TextBox>(editor, "TaskDescription").IsReadOnly);
                Assert.False(Control<ComboBox>(editor, "TaskStatus").IsEnabled);
                Assert.All(Descendants(editor).OfType<CheckBox>(), box => Assert.False(box.IsEnabled));
                Assert.False(Control<Button>(editor, "Save").IsEnabled);
                Assert.False(Control<Button>(editor, "Delete").IsEnabled);
                Assert.Single(Control<ComboBox>(editor, "TaskStatus").Items.Cast<object>());
            }
            finally { editor.Close(); }
        });

    [Fact]
    public void PersistenceFailureKeepsEditorOpenDirtyAndNeverReportsSaved()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            harness.SaveResult = false;
            var editor = new ProjectTaskEditorWindow(harness.Service, project.Id, null);
            bool closed = false;
            editor.Closed += (_, _) => closed = true;
            try
            {
                Control<TextBox>(editor, "TaskTitle").Text = "Retained dirty title";
                Click(editor, "Save");
                Assert.Equal(KanbanError.PersistenceFailed, editor.LastResult!.Error);
                Assert.False(closed);
                Assert.Equal("Retained dirty title", Control<TextBox>(editor, "TaskTitle").Text);
                string message = Control<TextBlock>(editor, "TaskEditorMessage").Text;
                Assert.Contains("in memory; not saved", message);
                Assert.DoesNotContain("Saved.", message);
                Assert.Single(harness.Document.KanbanBoards[0].Tasks);
            }
            finally { if (!closed) editor.Close(); }
        });

    [Theory]
    [InlineData(KanbanTaskStatus.Backlog)]
    [InlineData(KanbanTaskStatus.Review)]
    public void FailedCreateSaveRetriesTheSameTaskWithoutDuplicatingOrExtraNotifications(KanbanTaskStatus status)
        => WorkspaceViewTests.OnSta(() =>
        {
            using var harness = new UiHarness();
            var project = harness.AddProject();
            harness.SaveResult = false;
            var editor = new ProjectTaskEditorWindow(harness.Service, project.Id, null, initialStatus: status);
            bool closed = false;
            editor.Closed += (_, _) => closed = true;
            try
            {
                Control<TextBox>(editor, "TaskTitle").Text = "Retained task";
                Click(editor, "Save");
                var createdId = editor.CreatedTaskId;
                Assert.Equal(KanbanError.PersistenceFailed, editor.LastResult!.Error);
                Assert.NotEqual(Guid.Empty, createdId);
                Assert.Equal(createdId, Assert.Single(harness.Document.KanbanBoards[0].Tasks).Id);
                Assert.Equal(1, harness.Saves);
                Assert.Equal(1, harness.Changes);
                Assert.False(closed);

                harness.SaveResult = true;
                Control<TextBox>(editor, "TaskTitle").Text = "Retained and edited";
                Click(editor, "Save");

                Assert.True(editor.LastResult.Success, editor.LastResult.Message);
                Assert.True(closed);
                Assert.Equal(createdId, editor.CreatedTaskId);
                var task = Assert.Single(harness.Document.KanbanBoards[0].Tasks);
                Assert.Equal(createdId, task.Id);
                Assert.Equal("Retained and edited", task.Title);
                Assert.Equal(status, task.Status);
                Assert.Equal(2, harness.Saves);
                Assert.Equal(2, harness.Changes);
            }
            finally { if (!closed) editor.Close(); }
        });

    private static ProjectTaskEditorWindow Editor(UiHarness harness, WorkspaceZone project, KanbanBoard board, Guid taskId)
    {
        var view = KanbanRules.ToView(board)!;
        return new ProjectTaskEditorWindow(harness.Service, project.Id, view, view.Tasks.Single(task => task.Id == taskId));
    }

    private static KanbanTaskDraft Draft(string title) => new(title, "Description", Array.Empty<Guid>());

    private static IEnumerable<Border> ColumnBorders(DependencyObject window)
        => Descendants(window).OfType<Border>().Where(border => border.Name.StartsWith("KanbanColumn_", StringComparison.Ordinal));

    private static Border Column(DependencyObject window, KanbanTaskStatus status)
        => ColumnBorders(window).Single(border => border.Name == "KanbanColumn_" + status);

    private static T Control<T>(DependencyObject window, string name) where T : FrameworkElement
        => Descendants(window).OfType<T>().Single(control => control.Name == name);

    private static void Click(DependencyObject window, string name)
        => Control<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void SelectStatus(DependencyObject editor, KanbanTaskStatus status)
    {
        var combo = Control<ComboBox>(editor, "TaskStatus");
        combo.SelectedItem = combo.Items.Cast<object>().Single(item => item.ToString() == status.ToString());
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class UiHarness : IDisposable
    {
        internal readonly WorkspaceDocument Document = new();
        internal readonly ZoneService Zones;
        internal readonly KanbanService Service;
        internal readonly Guid Desktop = Guid.NewGuid();
        internal bool SaveResult = true;
        internal int Saves;
        internal int Changes;

        internal UiHarness()
        {
            Zones = new ZoneService(Document, () => Desktop, Save);
            Service = new KanbanService(Document, () => Desktop, Save, utcNow: () => KanbanTestData.Utc.AddMinutes(1));
            Service.Changed += () => Changes++;
        }

        internal WorkspaceZone AddProject()
        {
            var project = new WorkspaceZone
            {
                Id = Guid.NewGuid(), DesktopId = Desktop, Name = "Project", Bounds = new WorldRect { W = 800, H = 600 }
            };
            Document.Zones.Add(project);
            return project;
        }

        internal KanbanBoard AddBoard(WorkspaceZone project, params KanbanTask[] tasks)
        {
            var board = KanbanTestData.Board(tasks);
            board.Id = Guid.NewGuid();
            board.ProjectId = project.Id;
            Document.KanbanBoards.Add(board);
            return board;
        }

        private bool Save() { Saves++; return SaveResult; }
        public void Dispose() { }
    }
}
