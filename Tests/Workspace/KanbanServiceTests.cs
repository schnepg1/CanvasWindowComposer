
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public class KanbanServiceTests
{
    [Fact]
    public void PositionalTextDropsAndMovesPersistOnceAndRespectDesktopAndBoundaries()
    {
        using var harness = new Harness();
        var project = harness.AddProject().Id;
        var service = harness.Service;
        const KanbanTaskStatus status = KanbanTaskStatus.Backlog;
        Assert.True(service.CreateTask(project, Draft("First"), out var first).Success);
        Assert.True(service.CreateTaskAtStatus(project, Draft("Second"), status, out var second, 0).Success);
        Assert.Equal(second, service.GetBoard(project)!.Tasks.First().Id);
        Assert.True(service.MoveTask(project, second, status, 0).Success);
        Assert.Equal(KanbanError.InvalidInput, service.CreateTaskAtStatus(project, Draft("Invalid"), status, out _, 3).Error);
        Assert.Equal(2, harness.Saves);
        Assert.True(service.MoveTask(project, first, status, 0).Success);
        Assert.Equal(first, service.GetBoard(project)!.Tasks.First().Id);
        harness.Desktop = Guid.NewGuid();
        Assert.Equal(KanbanError.ProjectNotFound, service.MoveTask(project, second, status, 0).Error);
        Assert.Equal(3, harness.Saves);
        Assert.Equal(3, harness.Changes);
    }

    [Fact]
    public void FullCanvasCannotConsumeDraggedTask()
    {
        using var harness = new Harness();
        var project = harness.AddProject().Id;
        harness.Service.CreateTask(project, Draft("Keep"), out var id);
        var hit = new KanbanInlineHit(project, KanbanInlineAction.EditTask, KanbanTaskStatus.Backlog, id, "Keep");
        CanvasAnnotation Card() => new(Guid.NewGuid(), harness.Desktop, AnnotationKind.Text, new(0, 0), new(300, 160), Text: "Keep");
        var document = new AnnotationDocument(Enumerable.Range(0, AnnotationDocument.MaximumItems).Select(_ => Card()).ToArray());
        var result = OverviewManager.TransferTaskToCanvas(harness.Service, hit, document, Card());
        Assert.Equal(KanbanError.LimitReached, result.Error);
        Assert.Equal(id, Assert.Single(harness.Service.GetBoard(project)!.Tasks).Id);
        Assert.Equal(1, harness.Saves);
        Assert.Equal(0, document.Revision);
    }

    [Theory]
    [InlineData(KanbanTaskStatus.Ready)]
    [InlineData(KanbanTaskStatus.Review)]
    [InlineData(KanbanTaskStatus.Done)]
    [InlineData(KanbanTaskStatus.Blocked)]
    [InlineData(KanbanTaskStatus.Archived)]
    public void DropCreatesInRequestedColumnWithOneSave(KanbanTaskStatus status)
    {
        using var harness = new Harness();
        var project = harness.AddProject().Id;
        var rejected = harness.Service.CreateTaskAtStatus(project, Draft("Test"), KanbanTaskStatus.Running, out _);
        Assert.Equal(KanbanError.ExecutionControlled, rejected.Error);
        Assert.Empty(harness.Document.KanbanBoards);
        var result = harness.Service.CreateTaskAtStatus(project, Draft("Test"), status, out var id);
        Assert.True(result.Success);
        var task = Assert.Single(harness.Service.GetBoard(project)!.Tasks);
        Assert.Equal(id, task.Id);
        Assert.Equal(status, task.Status);
        Assert.Equal(1, harness.Saves);
        Assert.Equal(1, harness.Changes);
    }

    [Fact]
    public void InlineMovePreservesFieldsAndRejectsOtherProjectsAndInvalidTransitions()
    {
        using var harness = new Harness();
        var project = harness.AddProject().Id;
        var commands = harness.Service;
        commands.CreateTask(project, Draft("Pending"), out var prerequisite);
        commands.CreateTask(project, new("Task", "Body", [prerequisite]), out var id);
        var board = commands.GetBoard(project)!;
        var task = board.Tasks.Single(t => t.Id == id);
        Assert.True(KanbanInlineLayout.TryLayout(1000, 500, null, board, out var layout));
        KanbanDropTarget Resolve(KanbanTaskStatus status, Guid? target = null)
        {
            var rect = status == task.Status
                ? layout.Columns.Single(column => column.Status == status).Cards.Single(card => card.TaskId == id).Rect
                : layout.Columns.Single(column => column.Status == status).Rect;
            return KanbanDropTarget.Resolve(target ?? project, layout, rect.X + 1, rect.Y + 1, project, task);
        }
        Assert.NotNull(Resolve(KanbanTaskStatus.Ready).Move(commands, task));
        Assert.NotNull(Resolve(KanbanTaskStatus.Done).Move(commands, task));
        Assert.NotNull(Resolve(KanbanTaskStatus.Blocked, Guid.NewGuid()).Move(commands, task));
        Assert.Null(Resolve(KanbanTaskStatus.Backlog).Move(commands, task));
        Assert.Equal(2, harness.Saves);
        Assert.Null(Resolve(KanbanTaskStatus.Blocked).Move(commands, task));
        Assert.Equal(3, harness.Saves);
        var moved = commands.GetBoard(project)!.Tasks.Single(t => t.Id == id);
        Assert.Equal(KanbanTaskStatus.Blocked, moved.Status);
        Assert.Equal(task.Title, moved.Title);
        Assert.Equal(task.Description, moved.Description);
        Assert.Equal(prerequisite, Assert.Single(moved.DependencyIds));
    }

    [Fact]
    public void OpeningOrSearchingDoesNotCreateOrSaveABoard()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        Assert.Null(harness.Service.GetBoard(project.Id));
        Assert.Empty(harness.Document.KanbanBoards);
        Assert.Equal(0, harness.Saves);
        Assert.Equal(0, harness.Changes);
    }

    [Fact]
    public void FirstValidCreateLazilyAddsOneBoardAndReturnsDetachedViews()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        var boardId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        harness.Ids.Enqueue(boardId);
        harness.Ids.Enqueue(taskId);
        var result = harness.Service.CreateTask(project.Id, Draft("First"), out var createdId);
        Assert.True(result.Success, result.Message);
        Assert.Equal(taskId, createdId);
        var board = Assert.Single(harness.Document.KanbanBoards);
        Assert.Equal(boardId, board.Id);
        Assert.Equal(project.Id, board.ProjectId);
        Assert.Equal(1, harness.Saves);
        Assert.Equal(1, harness.Changes);

        var view = harness.Service.GetBoard(project.Id)!;
        Assert.Throws<NotSupportedException>(() => ((IList<KanbanTaskView>)view.Tasks).Clear());
        Assert.Equal("First", Assert.Single(view.Tasks).Title);
        Assert.True(harness.Service.CreateTask(project.Id, Draft("Second"), out _).Success);
        Assert.Single(harness.Document.KanbanBoards);
        Assert.Single(view.Tasks);
    }

    [Fact]
    public void InvalidFirstCreateDoesNotRetainEmptyBoardOrNotify()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        var result = harness.Service.CreateTask(project.Id, Draft(" "), out var taskId);
        Assert.Equal(KanbanError.InvalidInput, result.Error);
        Assert.Equal(Guid.Empty, taskId);
        Assert.Empty(harness.Document.KanbanBoards);
        Assert.Equal(0, harness.Saves);
        Assert.Equal(0, harness.Changes);
    }

    [Fact]
    public void ProjectsDesktopsAndNestedAreasRemainIndependent()
    {
        using var harness = new Harness();
        var parent = harness.AddProject();
        var nested = harness.AddProject();
        nested.Bounds = new WorldRect { X = 10, Y = 10, W = 100, H = 100 };
        parent.Bounds = new WorldRect { W = 1000, H = 1000 };
        var otherDesktopProject = harness.AddProject();
        otherDesktopProject.DesktopId = Guid.NewGuid();

        Assert.True(harness.Service.CreateTask(parent.Id, Draft("Parent"), out _).Success);
        Assert.True(harness.Service.CreateTask(nested.Id, Draft("Nested"), out _).Success);
        Assert.Equal("Parent", Assert.Single(harness.Service.GetBoard(parent.Id)!.Tasks).Title);
        Assert.Equal("Nested", Assert.Single(harness.Service.GetBoard(nested.Id)!.Tasks).Title);
        Assert.Null(harness.Service.GetBoard(otherDesktopProject.Id));
        Assert.Equal(KanbanError.ProjectNotFound,
            harness.Service.CreateTask(otherDesktopProject.Id, Draft("Wrong desktop"), out _).Error);
        Assert.Equal(2, harness.Document.KanbanBoards.Count);
    }

    [Fact]
    public void MissionTemporaryMissingAndStaleProjectsCannotMutate()
    {
        using var harness = new Harness();
        var temporary = harness.AddProject(); temporary.IsTemporaryArea = true;
        var mission = harness.AddProject(); mission.AgentTaskId = "mission";
        foreach (var id in new[] { temporary.Id, mission.Id, Guid.NewGuid() })
        {
            Assert.Null(harness.Service.GetBoard(id));
            Assert.Equal(KanbanError.ProjectNotFound, harness.Service.CreateTask(id, Draft("No"), out _).Error);
            Assert.Equal(KanbanError.ProjectNotFound,
                harness.Service.UpdateTask(id, Guid.NewGuid(), Draft("No"), KanbanTaskStatus.Backlog).Error);
            Assert.Equal(KanbanError.ProjectNotFound, harness.Service.DeleteTask(id, Guid.NewGuid()).Error);
        }
        Assert.Empty(harness.Document.KanbanBoards);
        Assert.Equal(0, harness.Saves);
    }

    [Fact]
    public void DomainRejectionsDoNotSaveOrRaiseChanged()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        Assert.True(harness.Service.CreateTask(project.Id, Draft("Task"), out var taskId).Success);
        int saves = harness.Saves;
        int changes = harness.Changes;
        var result = harness.Service.UpdateTask(project.Id, taskId, Draft("Task"), KanbanTaskStatus.Running);
        Assert.Equal(KanbanError.ExecutionControlled, result.Error);
        Assert.Equal(saves, harness.Saves);
        Assert.Equal(changes, harness.Changes);
        Assert.Equal(KanbanError.TaskNotFound, harness.Service.DeleteTask(project.Id, Guid.NewGuid()).Error);
        Assert.Equal(saves, harness.Saves);
        Assert.Equal(changes, harness.Changes);
    }

    [Fact]
    public void SaveFailureRetainsOneInMemoryTaskAndRetryDoesNotDuplicateIt()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        harness.SaveResult = false;
        var result = harness.Service.CreateTask(project.Id, Draft("Retained"), out var taskId);
        Assert.Equal(KanbanError.PersistenceFailed, result.Error);
        Assert.Contains("in memory; not saved", result.Message);
        Assert.NotEqual(Guid.Empty, taskId);
        Assert.Equal(1, harness.Saves);
        Assert.Equal(1, harness.Changes);
        Assert.Single(Assert.Single(harness.Document.KanbanBoards).Tasks);

        harness.SaveResult = true;
        result = harness.Service.UpdateTask(project.Id, taskId, Draft("Retained"), KanbanTaskStatus.Backlog);
        Assert.True(result.Success, result.Message);
        Assert.Equal(2, harness.Saves);
        Assert.Equal(2, harness.Changes);
        Assert.Single(Assert.Single(harness.Document.KanbanBoards).Tasks);
        Assert.Equal(KanbanTestData.Utc, Assert.Single(harness.Service.GetBoard(project.Id)!.Tasks).UpdatedAtUtc);
    }

    [Fact]
    public void SuccessfulUpdateAndDeleteEachSaveAndNotifyExactlyOnce()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        harness.Service.CreateTask(project.Id, Draft("Task"), out var taskId);
        Assert.True(harness.Service.UpdateTask(project.Id, taskId, Draft("Changed"), KanbanTaskStatus.Blocked).Success);
        Assert.Equal(2, harness.Saves);
        Assert.Equal(2, harness.Changes);
        Assert.True(harness.Service.DeleteTask(project.Id, taskId).Success);
        Assert.Equal(3, harness.Saves);
        Assert.Equal(3, harness.Changes);
        Assert.Empty(harness.Service.GetBoard(project.Id)!.Tasks);
    }

    [Fact]
    public void ZoneRemovalDeletesOnlyItsBoardInTheSameMutation()
    {
        using var harness = new Harness();
        var first = harness.AddProject();
        var second = harness.AddProject();
        harness.Service.CreateTask(first.Id, Draft("First"), out _);
        harness.Service.CreateTask(second.Id, Draft("Second"), out _);
        int saves = harness.Saves;
        Assert.True(harness.Zones.Remove(first.Id));
        Assert.Equal(saves + 1, harness.Saves);
        Assert.DoesNotContain(harness.Document.Zones, zone => zone.Id == first.Id);
        Assert.DoesNotContain(harness.Document.KanbanBoards, board => board.ProjectId == first.Id);
        Assert.Equal("Second", Assert.Single(harness.Service.GetBoard(second.Id)!.Tasks).Title);
        Assert.Null(harness.Service.GetBoard(first.Id));
        Assert.Equal(KanbanError.ProjectNotFound, harness.Service.CreateTask(first.Id, Draft("Stale"), out _).Error);
    }

    [Fact]
    public void WorkspaceServiceExposesAdapterUsingCentralPersistence()
    {
        var document = new WorkspaceDocument();
        var project = new WorkspaceZone
        {
            Id = Guid.NewGuid(), Name = "Project", Bounds = new WorldRect { W = 800, H = 600 }
        };
        document.Zones.Add(project);
        using var rig = new WorkspaceHarness(document);
        var result = rig.Workspace.Kanban.CreateTask(project.Id, Draft("Integrated"), out var taskId);
        Assert.True(result.Success, result.Message);
        Assert.Equal(taskId, Assert.Single(Assert.Single(rig.Store.Document.KanbanBoards).Tasks).Id);
        Assert.True(rig.Workspace.Kanban.GetBoard(project.Id)!.Tasks.Any());
    }

    [Fact]
    public void RevisionAdvancesOnlyWhenABoardChangeIsCommitted()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        Assert.Equal(0, harness.Service.Revision);
        Assert.True(harness.Service.CreateTask(project.Id, Draft("Task"), out var taskId).Success);
        Assert.Equal(1, harness.Service.Revision);
        Assert.Equal(KanbanError.TaskNotFound, harness.Service.DeleteTask(project.Id, Guid.NewGuid()).Error);
        Assert.Equal(1, harness.Service.Revision);
        Assert.True(harness.Service.UpdateTask(project.Id, taskId, Draft("Task"), KanbanTaskStatus.Blocked).Success);
        Assert.Equal(2, harness.Service.Revision);
    }

    [Fact]
    public void ExecutionTransition_ClaimPersistsAndRaisesChanged()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        var prereq = KanbanTestData.Task("Prereq", KanbanTaskStatus.Done);
        var worker = KanbanTestData.Task("Worker", KanbanTaskStatus.Ready, dependencies: [prereq.Id]);
        var board = KanbanTestData.Board(worker, prereq);
        board.ProjectId = project.Id;
        harness.Document.KanbanBoards.Add(board);

        int saves = harness.Saves;
        int changes = harness.Changes;

        var result = harness.Service.ExecutionTransition(project.Id, worker.Id, KanbanTaskStatus.Running);

        Assert.True(result.Success, result.Message);
        Assert.Equal(KanbanTaskStatus.Running, worker.Status);
        Assert.True(harness.Saves > saves);
        Assert.True(harness.Changes > changes);
        Assert.Equal(KanbanTaskStatus.Running,
            harness.Service.GetBoard(project.Id)!.Tasks.Single(t => t.Id == worker.Id).Status);
    }

    [Fact]
    public void ExecutionTransition_RejectsMissionTemporaryOtherDesktopAndMissingProjects()
    {
        using var harness = new Harness();
        var temporary = harness.AddProject(); temporary.IsTemporaryArea = true;
        var mission = harness.AddProject(); mission.AgentTaskId = "mission";
        var otherDesktop = harness.AddProject(); otherDesktop.DesktopId = Guid.NewGuid();

        foreach (var id in new[] { temporary.Id, mission.Id, otherDesktop.Id, Guid.NewGuid() })
        {
            var result = harness.Service.ExecutionTransition(id, Guid.NewGuid(), KanbanTaskStatus.Running);
            Assert.Equal(KanbanError.ProjectNotFound, result.Error);
        }

        Assert.Empty(harness.Document.KanbanBoards);
        Assert.Equal(0, harness.Saves);
        Assert.Equal(0, harness.Changes);
    }

    [Fact]
    public void ExecutionTransition_SaveFailureKeepsInMemoryMoveRevisionAndChanged()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        var worker = KanbanTestData.Task("Worker", KanbanTaskStatus.Ready);
        var board = KanbanTestData.Board(worker);
        board.ProjectId = project.Id;
        harness.Document.KanbanBoards.Add(board);

        harness.SaveResult = false;
        var result = harness.Service.ExecutionTransition(project.Id, worker.Id, KanbanTaskStatus.Running);

        Assert.Equal(KanbanError.PersistenceFailed, result.Error);
        Assert.Contains("in memory; not saved", result.Message);
        // Persist mutates in memory, advances Revision and raises Changed before reporting the failed save.
        Assert.Equal(KanbanTaskStatus.Running, worker.Status);
        Assert.Equal(1, harness.Saves);
        Assert.Equal(1, harness.Changes);
        Assert.Equal(1, harness.Service.Revision);
    }

    [Fact]
    public void ResolveProject_MatchesZoneIdOrCanonicalFolderAndExcludesMissions()
    {
        using var harness = new Harness();
        var project = harness.AddProject();
        string folder = Path.Combine(Path.GetTempPath(), "kanban-resolve-" + Guid.NewGuid().ToString("N"));
        project.ProjectFolderPath = folder;

        var mission = harness.AddProject();
        mission.AgentTaskId = "mission";
        mission.ProjectFolderPath = folder + "-mission";

        Assert.Equal(project.Id, harness.Service.ResolveProject(project.Id.ToString()));
        Assert.Equal(project.Id, harness.Service.ResolveProject(folder));
        Assert.Equal(project.Id, harness.Service.ResolveProject(folder + Path.DirectorySeparatorChar));
        Assert.Equal(project.Id, harness.Service.ResolveProject(folder.ToUpperInvariant()));

        Assert.Null(harness.Service.ResolveProject(mission.Id.ToString()));
        Assert.Null(harness.Service.ResolveProject(mission.ProjectFolderPath));

        Assert.Null(harness.Service.ResolveProject(null));
        Assert.Null(harness.Service.ResolveProject("not-a-guid-and-not-a-rooted-path"));
    }

    [Fact]
    public void ListProjects_CountsStatusesAndExcludesTemporaryAndMissionZones()
    {
        using var harness = new Harness();
        var first = harness.AddProject();
        var second = harness.AddProject();
        var temporary = harness.AddProject(); temporary.IsTemporaryArea = true;
        var mission = harness.AddProject(); mission.AgentTaskId = "mission";

        var board = new KanbanBoard { Id = Guid.NewGuid(), ProjectId = first.Id };
        board.Tasks.Add(KanbanTestData.Task("Ready", KanbanTaskStatus.Ready));
        board.Tasks.Add(KanbanTestData.Task("Running", KanbanTaskStatus.Running));
        board.Tasks.Add(KanbanTestData.Task("Done1", KanbanTaskStatus.Done));
        board.Tasks.Add(KanbanTestData.Task("Done2", KanbanTaskStatus.Done));
        board.Tasks.Add(KanbanTestData.Task("Blocked", KanbanTaskStatus.Blocked));
        harness.Document.KanbanBoards.Add(board);

        var projects = ((IKanbanExecutionCommands)harness.Service).ListProjects();

        Assert.Equal(2, projects.Count);
        Assert.DoesNotContain(projects, p => p.ProjectId == temporary.Id || p.ProjectId == mission.Id);

        var firstInfo = projects.Single(p => p.ProjectId == first.Id);
        Assert.Equal(board.Id, firstInfo.BoardId);
        Assert.Equal(5, firstInfo.Total);
        Assert.Equal(1, firstInfo.Ready);
        Assert.Equal(1, firstInfo.Running);
        Assert.Equal(0, firstInfo.Review);
        Assert.Equal(2, firstInfo.Done);
        Assert.Equal(1, firstInfo.Blocked);

        var secondInfo = projects.Single(p => p.ProjectId == second.Id);
        Assert.Null(secondInfo.BoardId);
        Assert.Equal(0, secondInfo.Total);
    }

    private static KanbanTaskDraft Draft(string title) => new(title, "Description", Array.Empty<Guid>());

    private sealed class Harness : IDisposable
    {
        internal readonly WorkspaceDocument Document = new();
        internal readonly Queue<Guid> Ids = new();
        internal readonly KanbanService Service;
        internal readonly ZoneService Zones;
        internal Guid Desktop = Guid.NewGuid();
        internal bool SaveResult = true;
        internal int Saves;
        internal int Changes;

        internal Harness()
        {
            Service = new KanbanService(Document, () => Desktop, Save,
                () => Ids.Count > 0 ? Ids.Dequeue() : Guid.NewGuid(), () => KanbanTestData.Utc);
            Zones = new ZoneService(Document, () => Desktop, Save);
            Service.Changed += () => Changes++;
        }

        internal WorkspaceZone AddProject()
        {
            var project = new WorkspaceZone
            {
                Id = Guid.NewGuid(), DesktopId = Desktop, Name = "Project " + Document.Zones.Count,
                Bounds = new WorldRect { W = 800, H = 600 }
            };
            Document.Zones.Add(project);
            return project;
        }

        private bool Save() { Saves++; return SaveResult; }
        public void Dispose() { }
    }
}
