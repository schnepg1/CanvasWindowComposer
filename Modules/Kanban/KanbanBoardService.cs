namespace CanvasDesktop.Kanban;

/// <summary>Atomic manual operations on one mutable board aggregate.</summary>
public sealed class KanbanBoardService
{
    private readonly KanbanBoard _board;

    public KanbanBoardService(KanbanBoard board)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
    }

    public KanbanResult CreateTask(
        KanbanTaskDraft draft,
        Guid newTaskId,
        DateTimeOffset utcNow,
        out Guid createdTaskId)
        => CreateTaskAtStatus(draft, KanbanTaskStatus.Backlog, newTaskId, utcNow, out createdTaskId);

    public KanbanResult CreateTaskAtStatus(
        KanbanTaskDraft draft,
        KanbanTaskStatus status,
        Guid newTaskId,
        DateTimeOffset utcNow,
        out Guid createdTaskId)
    {
        createdTaskId = Guid.Empty;
        if (!ValidAggregate(out var failure)) return failure;
        if (status == KanbanTaskStatus.Running)
            return KanbanResult.Failed(KanbanError.ExecutionControlled, "Running is reserved for execution.");
        if (!Enum.IsDefined(status))
            return KanbanResult.Failed(KanbanError.InvalidTransition, "Select a valid task status.");
        if (newTaskId == Guid.Empty)
            return KanbanResult.Failed(KanbanError.InvalidInput, "A new task requires a non-empty ID.");
        if (_board.Tasks.Count >= KanbanRules.MaximumTasksPerBoard)
            return KanbanResult.Failed(KanbanError.LimitReached,
                $"A board cannot contain more than {KanbanRules.MaximumTasksPerBoard} tasks.");
        if (!KanbanRules.TryNormalizeDraft(draft, out var title, out var description, out var dependencies, out failure))
            return failure!;
        if (!TryNormalizeMutationTime(utcNow, out var timestamp, out failure)) return failure!;
        if (dependencies.Contains(newTaskId))
            return KanbanResult.Failed(KanbanError.InvalidInput, "A task cannot depend on itself.");

        var task = new KanbanTask
        {
            Id = newTaskId,
            Title = title,
            Description = description,
            Status = status,
            DependencyIds = dependencies,
            CreatedAtUtc = timestamp,
            UpdatedAtUtc = timestamp
        };
        var candidate = KanbanRules.Clone(_board);
        candidate.Tasks.Add(task);
        if (!KanbanRules.TryValidate(candidate, out var error))
            return KanbanResult.Failed(KanbanError.InvalidInput, error);

        if (status == KanbanTaskStatus.Ready && KanbanRules.UnmetDependencies(candidate, task).Count > 0)
            return KanbanResult.Failed(KanbanError.DependenciesNotReady,
                "Every prerequisite must be Done before the task can enter Ready.");

        createdTaskId = newTaskId;
        _board.Tasks.Add(task);
        return KanbanResult.Succeeded();
    }

    public KanbanResult UpdateTask(
        Guid taskId,
        KanbanTaskDraft draft,
        KanbanTaskStatus targetStatus,
        DateTimeOffset utcNow)
    {
        if (!ValidAggregate(out var failure)) return failure;
        var task = _board.Tasks.FirstOrDefault(candidate => candidate.Id == taskId);
        if (task == null) return KanbanResult.Failed(KanbanError.TaskNotFound, "The selected task no longer exists.");
        if (task.Status == KanbanTaskStatus.Running || targetStatus == KanbanTaskStatus.Running)
            return KanbanResult.Failed(KanbanError.ExecutionControlled,
                "Running tasks are controlled by execution and are read-only in this phase.");
        if (!Enum.IsDefined(targetStatus))
            return KanbanResult.Failed(KanbanError.InvalidTransition, "Select a valid task status.");
        if (!KanbanRules.TryNormalizeDraft(draft, out var title, out var description, out var dependencies, out failure))
            return failure!;
        if (dependencies.Contains(taskId))
            return KanbanResult.Failed(KanbanError.InvalidInput, "A task cannot depend on itself.");
        if (targetStatus != task.Status && !KanbanRules.AllowedTransitions(task.Status).Contains(targetStatus))
            return KanbanResult.Failed(KanbanError.InvalidTransition,
                $"A task cannot move directly from {task.Status} to {targetStatus}.");

        var candidate = KanbanRules.Clone(_board);
        var replacement = candidate.Tasks.First(existing => existing.Id == taskId);
        replacement.Title = title;
        replacement.Description = description;
        replacement.DependencyIds = dependencies;
        replacement.Status = targetStatus;
        if (!KanbanRules.TryValidate(candidate, out var error))
        {
            if (KanbanRules.ContainsDependencyCycle(candidate))
                return KanbanResult.Failed(KanbanError.DependencyCycle,
                    "Those prerequisites would create a dependency cycle.");
            return KanbanResult.Failed(KanbanError.InvalidInput, error);
        }

        if (targetStatus == KanbanTaskStatus.Ready && task.Status != KanbanTaskStatus.Ready
            && KanbanRules.UnmetDependencies(candidate, replacement).Count > 0)
            return KanbanResult.Failed(KanbanError.DependenciesNotReady,
                "Every prerequisite must be Done before the task can enter Ready.");

        bool changed = task.Title != title || task.Description != description || task.Status != targetStatus
            || !task.DependencyIds.SequenceEqual(dependencies);
        if (!changed) return KanbanResult.Succeeded();
        if (!TryNormalizeMutationTime(utcNow, out var timestamp, out failure)) return failure!;
        replacement.UpdatedAtUtc = timestamp;
        if (!KanbanRules.TryValidate(candidate, out error))
            return KanbanResult.Failed(KanbanError.InvalidInput, error);

        // Commit only after the complete replacement graph, lifecycle and timestamps validate.
        task.Title = title;
        task.Description = description;
        task.DependencyIds = dependencies;
        task.Status = targetStatus;
        task.UpdatedAtUtc = timestamp;
        return KanbanResult.Succeeded();
    }

    public KanbanResult DeleteTask(Guid taskId)
    {
        if (!ValidAggregate(out var failure)) return failure;
        var task = _board.Tasks.FirstOrDefault(candidate => candidate.Id == taskId);
        if (task == null) return KanbanResult.Failed(KanbanError.TaskNotFound, "The selected task no longer exists.");
        if (task.Status == KanbanTaskStatus.Running)
            return KanbanResult.Failed(KanbanError.ExecutionControlled,
                "Running tasks are controlled by execution and cannot be deleted in this phase.");
        if (_board.Tasks.Any(candidate => candidate.DependencyIds.Contains(taskId)))
            return KanbanResult.Failed(KanbanError.TaskReferenced,
                "Another task depends on this task. Archive it instead of deleting it.");
        _board.Tasks.Remove(task);
        return KanbanResult.Succeeded();
    }

    private bool ValidAggregate(out KanbanResult failure)
    {
        if (KanbanRules.TryValidate(_board, out var error))
        {
            failure = null!;
            return true;
        }
        failure = KanbanResult.Failed(KanbanError.InvalidBoard, error);
        return false;
    }

    private static bool TryNormalizeMutationTime(
        DateTimeOffset utcNow,
        out DateTimeOffset timestamp,
        out KanbanResult? failure)
    {
        timestamp = utcNow.ToUniversalTime();
        failure = null;
        if (timestamp == default)
        {
            failure = KanbanResult.Failed(KanbanError.InvalidInput, "A task mutation requires a valid UTC timestamp.");
            return false;
        }
        return true;
    }
}
