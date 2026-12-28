namespace CanvasDesktop.Tests;

public sealed class KanbanExecutionTransitionTests
{
    [Fact]
    public void ClaimHandoffReclaimAndBlock_FollowExecutionAllowlist()
    {
        var task = KanbanTestData.Task("Worker task", KanbanTaskStatus.Ready);
        var board = KanbanTestData.Board(task);
        var service = new KanbanBoardService(board);

        // Ready -> Running (worker claim).
        var claim = service.TransitionExecution(task.Id, KanbanTaskStatus.Running, KanbanTestData.Utc);
        Assert.True(claim.Success, claim.Message);
        Assert.Equal(KanbanTaskStatus.Running, task.Status);

        // Running -> Review (programmer handoff).
        var handoff = service.TransitionExecution(task.Id, KanbanTaskStatus.Review, KanbanTestData.Utc.AddMinutes(1));
        Assert.True(handoff.Success, handoff.Message);
        Assert.Equal(KanbanTaskStatus.Review, task.Status);

        // Review -> Running (reviewer requests changes; programmer re-claims).
        var reclaim = service.TransitionExecution(task.Id, KanbanTaskStatus.Running, KanbanTestData.Utc.AddMinutes(2));
        Assert.True(reclaim.Success, reclaim.Message);
        Assert.Equal(KanbanTaskStatus.Running, task.Status);

        // Running -> Blocked (worker cannot proceed).
        var blocked = service.TransitionExecution(task.Id, KanbanTaskStatus.Blocked, KanbanTestData.Utc.AddMinutes(3));
        Assert.True(blocked.Success, blocked.Message);
        Assert.Equal(KanbanTaskStatus.Blocked, task.Status);
    }

    [Fact]
    public void ClaimRequiresEveryPrerequisiteToBeDoneAtClaimTime()
    {
        // A Ready task can hold an unmet prerequisite when a Done prerequisite reopens after Ready.
        var prerequisite = KanbanTestData.Task("Reopened prereq", KanbanTaskStatus.Running);
        var dependent = KanbanTestData.Task("Ready but blocked", KanbanTaskStatus.Ready, dependencies: [prerequisite.Id]);
        var board = KanbanTestData.Board(dependent, prerequisite);
        var service = new KanbanBoardService(board);

        var result = service.TransitionExecution(dependent.Id, KanbanTaskStatus.Running, KanbanTestData.Utc);

        Assert.Equal(KanbanError.DependenciesNotReady, result.Error);
        Assert.Equal(KanbanTaskStatus.Ready, dependent.Status);
        Assert.Equal(KanbanTaskStatus.Running, prerequisite.Status);
    }

    [Fact]
    public void ClaimSucceedsWhenPrerequisiteIsDone()
    {
        var prerequisite = KanbanTestData.Task("Done prereq", KanbanTaskStatus.Done);
        var task = KanbanTestData.Task("Ready worker", KanbanTaskStatus.Ready, dependencies: [prerequisite.Id]);
        var board = KanbanTestData.Board(task, prerequisite);

        var result = new KanbanBoardService(board).TransitionExecution(task.Id, KanbanTaskStatus.Running, KanbanTestData.Utc);

        Assert.True(result.Success, result.Message);
        Assert.Equal(KanbanTaskStatus.Running, task.Status);
    }

    [Theory]
    [InlineData(KanbanTaskStatus.Ready, KanbanTaskStatus.Done)]       // Ready -> Done is not an execution pair
    [InlineData(KanbanTaskStatus.Running, KanbanTaskStatus.Ready)]   // no direct Running -> Ready release
    [InlineData(KanbanTaskStatus.Blocked, KanbanTaskStatus.Running)] // Blocked -> Running must go via Ready
    [InlineData(KanbanTaskStatus.Done, KanbanTaskStatus.Running)]    // Done never re-enters Running directly
    public void InvalidExecutionPairsAreRejectedWithoutMutation(KanbanTaskStatus from, KanbanTaskStatus target)
    {
        var task = KanbanTestData.Task("Task", from);
        var board = KanbanTestData.Board(task);
        var before = task.Status;

        var result = new KanbanBoardService(board).TransitionExecution(task.Id, target, KanbanTestData.Utc);

        Assert.Equal(KanbanError.InvalidTransition, result.Error);
        Assert.Equal(before, task.Status);
    }

    [Fact]
    public void TransitionExecution_UnknownTask_ReturnsTaskNotFound()
    {
        var board = KanbanTestData.Board(KanbanTestData.Task("Other"));

        var result = new KanbanBoardService(board).TransitionExecution(Guid.NewGuid(), KanbanTaskStatus.Running, KanbanTestData.Utc);

        Assert.Equal(KanbanError.TaskNotFound, result.Error);
    }

    [Fact]
    public void PrivilegedClaimDoesNotUnlockManualRunningGuards()
    {
        var task = KanbanTestData.Task("Worker", KanbanTaskStatus.Ready);
        var board = KanbanTestData.Board(task);
        var service = new KanbanBoardService(board);

        Assert.True(service.TransitionExecution(task.Id, KanbanTaskStatus.Running, KanbanTestData.Utc).Success);
        Assert.Equal(KanbanTaskStatus.Running, task.Status);

        var draft = new KanbanTaskDraft(task.Title, task.Description, task.DependencyIds);

        var move = service.MoveTask(task.Id, KanbanTaskStatus.Review, 0, KanbanTestData.Utc.AddMinutes(1), out var changed);
        Assert.Equal(KanbanError.ExecutionControlled, move.Error);
        Assert.False(changed);

        var update = service.UpdateTask(task.Id, draft, KanbanTaskStatus.Running, KanbanTestData.Utc.AddMinutes(2));
        Assert.Equal(KanbanError.ExecutionControlled, update.Error);

        var delete = service.DeleteTask(task.Id);
        Assert.Equal(KanbanError.ExecutionControlled, delete.Error);

        Assert.Equal(KanbanTaskStatus.Running, task.Status);
    }
}
