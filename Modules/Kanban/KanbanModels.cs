using System.Text.Json.Serialization;

namespace CanvasDesktop.Kanban;

[JsonConverter(typeof(JsonStringEnumConverter<KanbanTaskStatus>))]
public enum KanbanTaskStatus
{
    Backlog = 0,
    Ready = 1,
    Running = 2,
    Review = 3,
    Done = 4,
    Blocked = 5,
    Archived = 6
}

public sealed class KanbanBoard
{
    public int SchemaVersion { get; set; } = KanbanRules.CurrentBoardSchemaVersion;
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public List<KanbanTask> Tasks { get; set; } = new();
}

public sealed class KanbanTask
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public KanbanTaskStatus Status { get; set; }
    public List<Guid> DependencyIds { get; set; } = new();
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed record KanbanTaskDraft(
    string Title,
    string Description,
    IReadOnlyCollection<Guid> DependencyIds);

public sealed record KanbanTaskView(
    Guid Id,
    string Title,
    string Description,
    KanbanTaskStatus Status,
    IReadOnlyList<Guid> DependencyIds,
    IReadOnlyList<Guid> UnmetDependencyIds,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record KanbanBoardView(
    Guid Id,
    Guid ProjectId,
    IReadOnlyList<KanbanTaskView> Tasks);

public enum KanbanError
{
    None,
    ProjectNotFound,
    TaskNotFound,
    InvalidInput,
    InvalidBoard,
    InvalidTransition,
    DependenciesNotReady,
    DependencyCycle,
    TaskReferenced,
    ExecutionControlled,
    LimitReached,
    PersistenceFailed
}

public sealed record KanbanResult(KanbanError Error, string? Message)
{
    public bool Success => Error == KanbanError.None;

    public static KanbanResult Succeeded() => new(KanbanError.None, null);

    public static KanbanResult Failed(KanbanError error, string message)
    {
        if (error == KanbanError.None) throw new ArgumentException("A failure requires a non-success error.", nameof(error));
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("A failure requires a user-safe message.", nameof(message));
        return new(error, message);
    }
}
