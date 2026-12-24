using System.Text.Json;

namespace CanvasDesktop.Tests;

public class KanbanBoardServiceTests
{
    [Fact]
    public void InvalidOrRedundantMovesDoNotChangeLegacyBoard()
    {
        var pending = KanbanTestData.Task("Pending");
        var blocked = KanbanTestData.Task("Blocked", KanbanTaskStatus.Blocked, dependencies: [pending.Id]);
        var running = KanbanTestData.Task("Locked", KanbanTaskStatus.Running);
        var board = KanbanTestData.Board(blocked, running, pending);
        var service = new KanbanBoardService(board);
        string before = Snapshot(board);
        KanbanError Move(KanbanTask task, KanbanTaskStatus status, int index = 0)
        {
            var result = service.MoveTask(task.Id, status, index, KanbanTestData.Utc, out var changed);
            Assert.False(changed);
            Assert.Equal(before, Snapshot(board));
            return result.Error;
        }
        Assert.Equal(KanbanError.None, Move(pending, pending.Status));
        Assert.Equal(KanbanError.InvalidInput, Move(blocked, pending.Status, -1));
        Assert.Equal(KanbanError.InvalidInput, Move(pending, pending.Status, 1));
        Assert.Equal(KanbanError.ExecutionControlled, Move(running, running.Status));
        Assert.Equal(KanbanError.ExecutionControlled, Move(blocked, running.Status));
        Assert.Equal(KanbanError.DependenciesNotReady, Move(blocked, KanbanTaskStatus.Ready));
        Assert.Equal(KanbanError.InvalidTransition, Move(pending, KanbanTaskStatus.Done));
    }

    [Fact]
    public void MovingToAnotherColumnInsertsAtRequestedIndexAndEditsAppend()
    {
        var source = KanbanTestData.Task("Incoming");
        var first = KanbanTestData.Task("First", KanbanTaskStatus.Ready);
        var last = KanbanTestData.Task("Last", KanbanTaskStatus.Ready);
        var board = KanbanTestData.Board(source, first, last);
        board.SchemaVersion = KanbanRules.OrderedBoardSchemaVersion;
        var service = new KanbanBoardService(board);
        Assert.True(service.MoveTask(source.Id, first.Status, 1, KanbanTestData.Utc, out var changed).Success);
        Assert.True(changed);
        Assert.Equal(new[] { first.Id, source.Id, last.Id }, KanbanRules.ToView(board)!.Tasks.Select(item => item.Id));
        var draft = new KanbanTaskDraft("Edited", "", []);
        Assert.True(service.UpdateTask(first.Id, draft, KanbanTaskStatus.Backlog, KanbanTestData.Utc).Success);
        Assert.True(service.UpdateTask(first.Id, draft, KanbanTaskStatus.Ready, KanbanTestData.Utc).Success);
        Assert.Equal(first.Id, KanbanRules.ToView(board)!.Tasks.Last().Id);
    }

    [Theory]
    [InlineData(KanbanTaskStatus.Ready, KanbanError.DependenciesNotReady)]
    [InlineData(KanbanTaskStatus.Running, KanbanError.ExecutionControlled)]
    [InlineData((KanbanTaskStatus)42, KanbanError.InvalidTransition)]
    public void RejectedInitialStatusDoesNotMutateBoard(KanbanTaskStatus status, KanbanError error)
    {
        var prerequisite = KanbanTestData.Task("Pending");
        var board = KanbanTestData.Board(prerequisite);
        var before = Snapshot(board);
        var result = new KanbanBoardService(board).CreateTaskAtStatus(
            new("Task", "", [prerequisite.Id]), status, Guid.NewGuid(), KanbanTestData.Utc, out var created);
        Assert.Equal(error, result.Error);
        Assert.Equal(Guid.Empty, created);
        Assert.Equal(before, Snapshot(board));
    }

    [Fact]
    public void CreateNormalizesInputAndStartsInBacklog()
    {
        var prerequisite = KanbanTestData.Task("Prerequisite", KanbanTaskStatus.Done);
        var other = KanbanTestData.Task("Other", KanbanTaskStatus.Done);
        var board = KanbanTestData.Board(prerequisite, other);
        var id = Guid.NewGuid();
        var offsetNow = KanbanTestData.Utc.AddHours(1).ToOffset(TimeSpan.FromHours(2));
        var result = new KanbanBoardService(board).CreateTask(
            new KanbanTaskDraft("  New task  ", "  Preserve this text  ", new[] { other.Id, prerequisite.Id, other.Id }),
            id, offsetNow, out var createdId);
        Assert.Equal(KanbanError.InvalidInput, result.Error); // Duplicate draft dependencies are rejected without mutation.
        Assert.Equal(Guid.Empty, createdId);
        Assert.Equal(2, board.Tasks.Count);

        result = new KanbanBoardService(board).CreateTask(
            new KanbanTaskDraft("  New task  ", "  Preserve this text  ", new[] { other.Id, prerequisite.Id }),
            id, offsetNow, out createdId);
        Assert.True(result.Success, result.Message);
        Assert.Equal(id, createdId);
        var task = board.Tasks.Single(candidate => candidate.Id == id);
        Assert.Equal("New task", task.Title);
        Assert.Equal("  Preserve this text  ", task.Description);
        Assert.Equal(KanbanTaskStatus.Backlog, task.Status);
        Assert.Equal(new[] { other.Id, prerequisite.Id }.OrderBy(value => value), task.DependencyIds);
        Assert.Equal(offsetNow.ToUniversalTime(), task.CreatedAtUtc);
        Assert.Equal(task.CreatedAtUtc, task.UpdatedAtUtc);
    }

    [Fact]
    public void InvalidCreateAndUpdateLeaveAggregateLogicallyUnchanged()
    {
        var first = KanbanTestData.Task("First");
        var second = KanbanTestData.Task("Second");
        var board = KanbanTestData.Board(first, second);
        string before = Snapshot(board);
        var service = new KanbanBoardService(board);
        Assert.False(service.CreateTask(new KanbanTaskDraft(" ", "", Array.Empty<Guid>()), Guid.NewGuid(), KanbanTestData.Utc, out _).Success);
        Assert.Equal(before, Snapshot(board));
        Assert.False(service.CreateTask(new KanbanTaskDraft("Duplicate", "", Array.Empty<Guid>()), first.Id, KanbanTestData.Utc, out _).Success);
        Assert.Equal(before, Snapshot(board));

        var result = service.UpdateTask(first.Id, new KanbanTaskDraft("Changed", "Changed", new[] { second.Id }),
            KanbanTaskStatus.Ready, KanbanTestData.Utc.AddMinutes(1));
        Assert.Equal(KanbanError.DependenciesNotReady, result.Error);
        Assert.Equal(before, Snapshot(board));
    }

    [Fact]
    public void UpdateChangesTextDependenciesAndStatusTogetherAndNoOpKeepsTimestamp()
    {
        var prerequisite = KanbanTestData.Task("Prerequisite", KanbanTaskStatus.Done);
        var task = KanbanTestData.Task("Original");
        var board = KanbanTestData.Board(task, prerequisite);
        var service = new KanbanBoardService(board);
        var later = KanbanTestData.Utc.AddMinutes(5);
        var result = service.UpdateTask(task.Id, new KanbanTaskDraft(" Updated ", "New description", new[] { prerequisite.Id }),
            KanbanTaskStatus.Ready, later);
        Assert.True(result.Success, result.Message);
        Assert.Equal("Updated", task.Title);
        Assert.Equal(KanbanTaskStatus.Ready, task.Status);
        Assert.Equal(later, task.UpdatedAtUtc);
        Assert.Equal(KanbanTestData.Utc, task.CreatedAtUtc);

        result = service.UpdateTask(task.Id, new KanbanTaskDraft("Updated", "New description", new[] { prerequisite.Id }),
            KanbanTaskStatus.Ready, default);
        Assert.True(result.Success, result.Message);
        Assert.Equal(later, task.UpdatedAtUtc);
    }

    [Fact]
    public void DirectAndTransitiveCyclesRejectWholeReplacement()
    {
        var a = KanbanTestData.Task("A");
        var b = KanbanTestData.Task("B");
        var c = KanbanTestData.Task("C", dependencies: new[] { a.Id });
        var board = KanbanTestData.Board(a, b, c);
        var result = new KanbanBoardService(board).UpdateTask(a.Id,
            new KanbanTaskDraft("A changed", "Changed", new[] { b.Id }), KanbanTaskStatus.Blocked,
            KanbanTestData.Utc.AddMinutes(1));
        Assert.True(result.Success, result.Message);
        result = new KanbanBoardService(board).UpdateTask(b.Id,
            new KanbanTaskDraft("B changed", "Changed", new[] { c.Id }), KanbanTaskStatus.Blocked,
            KanbanTestData.Utc.AddMinutes(2));
        Assert.Equal(KanbanError.DependencyCycle, result.Error);
        Assert.Equal("B", b.Title);
        Assert.Equal("Description", b.Description);
        Assert.Empty(b.DependencyIds);
        Assert.Equal(KanbanTaskStatus.Backlog, b.Status);
        Assert.Equal(KanbanTestData.Utc, b.UpdatedAtUtc);
    }

    [Fact]
    public void RunningCannotBeEnteredEditedOrDeleted()
    {
        var running = KanbanTestData.Task("Running", KanbanTaskStatus.Running);
        var other = KanbanTestData.Task("Other");
        var board = KanbanTestData.Board(running, other);
        string before = Snapshot(board);
        var service = new KanbanBoardService(board);
        Assert.Equal(KanbanError.ExecutionControlled,
            service.UpdateTask(running.Id, new KanbanTaskDraft("Running", "Description", Array.Empty<Guid>()),
                KanbanTaskStatus.Running, KanbanTestData.Utc.AddMinutes(1)).Error);
        Assert.Equal(KanbanError.ExecutionControlled,
            service.UpdateTask(other.Id, new KanbanTaskDraft("Other", "Description", Array.Empty<Guid>()),
                KanbanTaskStatus.Running, KanbanTestData.Utc.AddMinutes(1)).Error);
        Assert.Equal(KanbanError.ExecutionControlled, service.DeleteTask(running.Id).Error);
        Assert.Equal(before, Snapshot(board));
    }

    [Fact]
    public void DeleteRejectsReferencesIncludingArchivedDependents()
    {
        var prerequisite = KanbanTestData.Task("Prerequisite");
        var archived = KanbanTestData.Task("Archived dependent", KanbanTaskStatus.Archived, dependencies: new[] { prerequisite.Id });
        var board = KanbanTestData.Board(prerequisite, archived);
        var service = new KanbanBoardService(board);
        Assert.Equal(KanbanError.TaskReferenced, service.DeleteTask(prerequisite.Id).Error);
        Assert.Equal(2, board.Tasks.Count);
        Assert.True(service.DeleteTask(archived.Id).Success);
        Assert.True(service.DeleteTask(prerequisite.Id).Success);
        Assert.Empty(board.Tasks);
        Assert.Equal(KanbanError.TaskNotFound, service.DeleteTask(prerequisite.Id).Error);
    }

    [Theory]
    [InlineData(KanbanTaskStatus.Backlog)]
    [InlineData(KanbanTaskStatus.Ready)]
    [InlineData(KanbanTaskStatus.Running)]
    [InlineData(KanbanTaskStatus.Review)]
    [InlineData(KanbanTaskStatus.Blocked)]
    [InlineData(KanbanTaskStatus.Archived)]
    public void ReadyRequiresDonePrerequisitesAtTransitionTime(KanbanTaskStatus status)
    {
        var prerequisite = KanbanTestData.Task("Prerequisite", status);
        var task = KanbanTestData.Task("Dependent", dependencies: new[] { prerequisite.Id });
        var board = KanbanTestData.Board(task, prerequisite);
        string before = Snapshot(board);
        var result = new KanbanBoardService(board).UpdateTask(task.Id,
            new KanbanTaskDraft(task.Title, task.Description, task.DependencyIds), KanbanTaskStatus.Ready,
            KanbanTestData.Utc.AddMinutes(1));
        Assert.Equal(KanbanError.DependenciesNotReady, result.Error);
        Assert.Equal(before, Snapshot(board));
    }

    [Fact]
    public void ExistingReadyTaskDoesNotAutoRewriteWhenPrerequisiteReopens()
    {
        var prerequisite = KanbanTestData.Task("Prerequisite", KanbanTaskStatus.Done);
        var dependent = KanbanTestData.Task("Dependent", KanbanTaskStatus.Ready, dependencies: new[] { prerequisite.Id });
        var board = KanbanTestData.Board(dependent, prerequisite);
        var result = new KanbanBoardService(board).UpdateTask(prerequisite.Id,
            new KanbanTaskDraft(prerequisite.Title, prerequisite.Description, Array.Empty<Guid>()),
            KanbanTaskStatus.Review, KanbanTestData.Utc.AddMinutes(1));
        Assert.True(result.Success, result.Message);
        Assert.Equal(KanbanTaskStatus.Ready, dependent.Status);
        Assert.Equal(new[] { prerequisite.Id }, KanbanRules.UnmetDependencies(board, dependent));
    }

    [Fact]
    public void ManualReadyToReviewRecordsExternalWorkAndCanReachDone()
    {
        var task = KanbanTestData.Task("External work", KanbanTaskStatus.Ready);
        var board = KanbanTestData.Board(task);
        var service = new KanbanBoardService(board);
        Assert.True(service.UpdateTask(task.Id, new KanbanTaskDraft(task.Title, task.Description, Array.Empty<Guid>()),
            KanbanTaskStatus.Review, KanbanTestData.Utc.AddMinutes(1)).Success);
        Assert.True(service.UpdateTask(task.Id, new KanbanTaskDraft(task.Title, task.Description, Array.Empty<Guid>()),
            KanbanTaskStatus.Done, KanbanTestData.Utc.AddMinutes(2)).Success);
        Assert.Equal(KanbanTaskStatus.Done, task.Status);
    }

    [Fact]
    public void TaskAndDependencyLimitsAreEnforcedWithoutMutation()
    {
        var board = KanbanTestData.Board(Enumerable.Range(0, KanbanRules.MaximumTasksPerBoard)
            .Select(index => KanbanTestData.Task("Task " + index)).ToArray());
        string before = Snapshot(board);
        Assert.Equal(KanbanError.LimitReached, new KanbanBoardService(board).CreateTask(
            new KanbanTaskDraft("Overflow", "", Array.Empty<Guid>()), Guid.NewGuid(), KanbanTestData.Utc, out _).Error);
        Assert.Equal(before, Snapshot(board));

        board = KanbanTestData.Board(KanbanTestData.Task("Task"));
        before = Snapshot(board);
        var dependencies = Enumerable.Range(0, KanbanRules.MaximumDependenciesPerTask + 1).Select(_ => Guid.NewGuid()).ToArray();
        Assert.Equal(KanbanError.LimitReached, new KanbanBoardService(board).CreateTask(
            new KanbanTaskDraft("Too many", "", dependencies), Guid.NewGuid(), KanbanTestData.Utc, out _).Error);
        Assert.Equal(before, Snapshot(board));
    }

    [Fact]
    public void UpdateTimeCannotPrecedeCreation()
    {
        var task = KanbanTestData.Task("Task");
        var board = KanbanTestData.Board(task);
        string before = Snapshot(board);
        var result = new KanbanBoardService(board).UpdateTask(task.Id,
            new KanbanTaskDraft("Changed", task.Description, Array.Empty<Guid>()), task.Status,
            KanbanTestData.Utc.AddTicks(-1));
        Assert.False(result.Success);
        Assert.Equal(before, Snapshot(board));
    }

    private static string Snapshot(KanbanBoard board) => JsonSerializer.Serialize(board);
}
