using System.Collections.ObjectModel;

namespace CanvasDesktop.Kanban;

public static class KanbanRules
{
    // Default boards keep the original contract until a position cannot be represented by creation order.
    public const int DefaultBoardSchemaVersion = 1;
    public const int OrderedBoardSchemaVersion = 2;
    public const int MaximumTasksPerBoard = 2000;
    public const int MaximumDependenciesPerTask = 64;
    public const int MaximumTitleLength = 200;
    public const int MaximumDescriptionLength = 32000;

    private static readonly IReadOnlyList<KanbanTaskStatus> NoTransitions = Array.Empty<KanbanTaskStatus>();
    private static readonly IReadOnlyList<KanbanTaskStatus> BacklogTransitions = ReadOnly(new[]
        { KanbanTaskStatus.Ready, KanbanTaskStatus.Blocked, KanbanTaskStatus.Archived });
    private static readonly IReadOnlyList<KanbanTaskStatus> ReadyTransitions = ReadOnly(new[]
        { KanbanTaskStatus.Backlog, KanbanTaskStatus.Review, KanbanTaskStatus.Blocked, KanbanTaskStatus.Archived });
    private static readonly IReadOnlyList<KanbanTaskStatus> ReviewTransitions = ReadOnly(new[]
        { KanbanTaskStatus.Ready, KanbanTaskStatus.Done, KanbanTaskStatus.Blocked, KanbanTaskStatus.Archived });
    private static readonly IReadOnlyList<KanbanTaskStatus> DoneTransitions = ReadOnly(new[]
        { KanbanTaskStatus.Review, KanbanTaskStatus.Archived });
    private static readonly IReadOnlyList<KanbanTaskStatus> BlockedTransitions = ReadOnly(new[]
        { KanbanTaskStatus.Backlog, KanbanTaskStatus.Ready, KanbanTaskStatus.Archived });
    private static readonly IReadOnlyList<KanbanTaskStatus> ArchivedTransitions = ReadOnly(new[] { KanbanTaskStatus.Backlog });

    public static IReadOnlyList<KanbanTaskStatus> AllowedTransitions(KanbanTaskStatus status) => status switch
    {
        KanbanTaskStatus.Backlog => BacklogTransitions,
        KanbanTaskStatus.Ready => ReadyTransitions,
        KanbanTaskStatus.Running => NoTransitions,
        KanbanTaskStatus.Review => ReviewTransitions,
        KanbanTaskStatus.Done => DoneTransitions,
        KanbanTaskStatus.Blocked => BlockedTransitions,
        KanbanTaskStatus.Archived => ArchivedTransitions,
        _ => NoTransitions
    };

    // Privileged agent-execution allowlist. This is the ONLY path that enters or leaves Running.
    // It is deliberately separate from the manual matrix above: manual callers remain locked out
    // of Running, while the agent control plane (claim/handoff/block/re-claim) uses this map.
    private static readonly IReadOnlyDictionary<KanbanTaskStatus, IReadOnlySet<KanbanTaskStatus>> ExecutionTransitions =
        new Dictionary<KanbanTaskStatus, IReadOnlySet<KanbanTaskStatus>>
        {
            [KanbanTaskStatus.Ready] = new HashSet<KanbanTaskStatus> { KanbanTaskStatus.Running },
            [KanbanTaskStatus.Running] = new HashSet<KanbanTaskStatus> { KanbanTaskStatus.Review, KanbanTaskStatus.Blocked },
            [KanbanTaskStatus.Review] = new HashSet<KanbanTaskStatus> { KanbanTaskStatus.Running },
        };

    public static bool IsExecutionTransition(KanbanTaskStatus from, KanbanTaskStatus to) =>
        ExecutionTransitions.TryGetValue(from, out var targets) && targets.Contains(to);

    public static KanbanBoard Clone(KanbanBoard board)
    {
        ArgumentNullException.ThrowIfNull(board);
        return new KanbanBoard
        {
            SchemaVersion = board.SchemaVersion,
            Id = board.Id,
            ProjectId = board.ProjectId,
            Tasks = board.Tasks?.Select(CloneTask).ToList()!
        };
    }

    internal static IEnumerable<KanbanTask> DisplayOrder(KanbanBoard board)
    {
        // OrderBy is stable, so schema 2 retains the saved order within each column.
        var grouped = (board.Tasks ?? []).OrderBy(task => task.Status);
        return board.SchemaVersion == OrderedBoardSchemaVersion
            ? grouped : grouped.ThenBy(task => task.CreatedAtUtc).ThenBy(task => task.Id);
    }

    public static KanbanBoardView? ToView(KanbanBoard? board)
    {
        if (board == null) return null;
        var tasks = board.Tasks ?? new List<KanbanTask>();
        var byId = tasks.Where(task => task != null).ToDictionary(task => task.Id);
        var views = DisplayOrder(board)
            .Select(task => new KanbanTaskView(
                task.Id,
                task.Title,
                task.Description,
                task.Status,
                ReadOnly(task.DependencyIds.OrderBy(id => id)),
                ReadOnly(UnmetDependencies(task, byId)),
                task.CreatedAtUtc,
                task.UpdatedAtUtc))
            .ToArray();
        return new(board.Id, board.ProjectId, ReadOnly(views));
    }

    public static IReadOnlyList<Guid> UnmetDependencies(KanbanBoard board, KanbanTask task)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(task);
        var byId = (board.Tasks ?? new List<KanbanTask>()).Where(candidate => candidate != null)
            .ToDictionary(candidate => candidate.Id);
        return ReadOnly(UnmetDependencies(task, byId));
    }

    public static bool TryValidate(KanbanBoard? board, out string error)
    {
        if (board == null) return Invalid("The board is missing.", out error);
        if (board.SchemaVersion is not (DefaultBoardSchemaVersion or OrderedBoardSchemaVersion))
            return Invalid("The board schema version is not supported.", out error);
        if (board.Id == Guid.Empty || board.ProjectId == Guid.Empty)
            return Invalid("Board and project IDs must not be empty.", out error);
        if (board.Tasks == null) return Invalid("The board task list is missing.", out error);
        if (board.Tasks.Count > MaximumTasksPerBoard)
            return Invalid($"A board cannot contain more than {MaximumTasksPerBoard} tasks.", out error);

        var tasks = new Dictionary<Guid, KanbanTask>();
        foreach (var task in board.Tasks)
        {
            if (task == null) return Invalid("The board contains a missing task.", out error);
            if (task.Id == Guid.Empty || !tasks.TryAdd(task.Id, task))
                return Invalid("Task IDs must be non-empty and unique within a board.", out error);
            if (!Enum.IsDefined(task.Status)) return Invalid("A task has an unsupported status.", out error);
            if (!ValidTitle(task.Title)) return Invalid(TitleError, out error);
            if (task.Description == null || task.Description.Length > MaximumDescriptionLength)
                return Invalid(DescriptionError, out error);
            if (!ValidPersistedTimestamp(task.CreatedAtUtc) || !ValidPersistedTimestamp(task.UpdatedAtUtc))
                return Invalid("Task timestamps must be non-default UTC values.", out error);
            if (task.UpdatedAtUtc < task.CreatedAtUtc)
                return Invalid("A task's update time cannot precede its creation time.", out error);
            if (task.DependencyIds == null)
                return Invalid("A task dependency list is missing.", out error);
            if (task.DependencyIds.Count > MaximumDependenciesPerTask)
                return Invalid($"A task cannot have more than {MaximumDependenciesPerTask} prerequisites.", out error);

            var dependencies = new HashSet<Guid>();
            Guid previous = Guid.Empty;
            for (var index = 0; index < task.DependencyIds.Count; index++)
            {
                var dependencyId = task.DependencyIds[index];
                if (dependencyId == Guid.Empty || dependencyId == task.Id || !dependencies.Add(dependencyId))
                    return Invalid("Prerequisites must be non-empty, unique and different from the task.", out error);
                if (index > 0 && previous.CompareTo(dependencyId) >= 0)
                    return Invalid("Task prerequisites must be stored in stable ID order.", out error);
                previous = dependencyId;
            }
        }

        foreach (var task in board.Tasks)
            if (task.DependencyIds.Any(id => !tasks.ContainsKey(id)))
                return Invalid("Every prerequisite must belong to the same board.", out error);

        if (ContainsDependencyCycle(board))
            return Invalid("Task prerequisites cannot contain a cycle.", out error);

        error = "";
        return true;
    }

    internal static bool TryNormalizeDraft(
        KanbanTaskDraft? draft,
        out string title,
        out string description,
        out List<Guid> dependencyIds,
        out KanbanResult? failure)
    {
        title = "";
        description = "";
        dependencyIds = new List<Guid>();
        failure = null;
        if (draft == null || !ValidTitle(draft.Title))
        {
            failure = KanbanResult.Failed(KanbanError.InvalidInput, TitleError);
            return false;
        }
        if (draft.Description == null || draft.Description.Length > MaximumDescriptionLength)
        {
            failure = KanbanResult.Failed(KanbanError.InvalidInput, DescriptionError);
            return false;
        }
        if (draft.DependencyIds == null)
        {
            failure = KanbanResult.Failed(KanbanError.InvalidInput, "Choose a valid prerequisite list.");
            return false;
        }
        if (draft.DependencyIds.Count > MaximumDependenciesPerTask)
        {
            failure = KanbanResult.Failed(KanbanError.LimitReached,
                $"A task cannot have more than {MaximumDependenciesPerTask} prerequisites.");
            return false;
        }

        var unique = new HashSet<Guid>();
        foreach (var id in draft.DependencyIds)
            if (id == Guid.Empty || !unique.Add(id))
            {
                failure = KanbanResult.Failed(KanbanError.InvalidInput,
                    "Prerequisites must be non-empty and unique.");
                return false;
            }
        title = draft.Title.Trim();
        description = draft.Description;
        dependencyIds = unique.OrderBy(id => id).ToList();
        return true;
    }

    internal static bool ContainsDependencyCycle(KanbanBoard board)
    {
        if (board.Tasks == null || board.Tasks.Any(task => task == null || task.DependencyIds == null)) return false;
        var ids = board.Tasks.Select(task => task.Id).ToHashSet();
        if (ids.Count != board.Tasks.Count) return false;
        var remainingPrerequisites = new Dictionary<Guid, int>();
        var dependents = new Dictionary<Guid, List<Guid>>();
        foreach (var task in board.Tasks)
        {
            if (task.DependencyIds.Any(id => id == task.Id || !ids.Contains(id))
                || task.DependencyIds.Distinct().Count() != task.DependencyIds.Count) return false;
            remainingPrerequisites.Add(task.Id, task.DependencyIds.Count);
            foreach (var dependencyId in task.DependencyIds)
            {
                if (!dependents.TryGetValue(dependencyId, out var edges))
                    dependents.Add(dependencyId, edges = new List<Guid>());
                edges.Add(task.Id);
            }
        }

        // Kahn's algorithm keeps traversal bounded and the SortedSet makes ID tie-breaking deterministic.
        var ready = new SortedSet<Guid>(remainingPrerequisites.Where(pair => pair.Value == 0).Select(pair => pair.Key));
        var visited = 0;
        while (ready.Count > 0)
        {
            var id = ready.Min;
            ready.Remove(id);
            visited++;
            if (!dependents.TryGetValue(id, out var edges)) continue;
            edges.Sort();
            foreach (var dependentId in edges)
            {
                remainingPrerequisites[dependentId]--;
                if (remainingPrerequisites[dependentId] == 0) ready.Add(dependentId);
            }
        }
        return visited != board.Tasks.Count;
    }

    private static IEnumerable<Guid> UnmetDependencies(KanbanTask task, IReadOnlyDictionary<Guid, KanbanTask> byId)
        => task.DependencyIds.Where(id => !byId.TryGetValue(id, out var dependency) || dependency.Status != KanbanTaskStatus.Done)
            .OrderBy(id => id);

    private static bool ValidTitle(string? title)
        => title != null && title.Trim().Length is > 0 and <= MaximumTitleLength;

    private static bool ValidPersistedTimestamp(DateTimeOffset value)
        => value != default && value.Offset == TimeSpan.Zero;

    private const string TitleError = "Enter a task title between 1 and 200 characters after trimming.";
    private const string DescriptionError = "Task descriptions cannot exceed 32,000 characters.";

    private static bool Invalid(string message, out string error)
    {
        error = message;
        return false;
    }

    private static ReadOnlyCollection<T> ReadOnly<T>(IEnumerable<T> values) => new(values.ToArray());

    private static KanbanTask CloneTask(KanbanTask task) => new()
    {
        Id = task.Id,
        Title = task.Title,
        Description = task.Description,
        Status = task.Status,
        DependencyIds = new List<Guid>(task.DependencyIds),
        CreatedAtUtc = task.CreatedAtUtc.ToUniversalTime(),
        UpdatedAtUtc = task.UpdatedAtUtc.ToUniversalTime()
    };
}
