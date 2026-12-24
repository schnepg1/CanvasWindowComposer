using System;
using System.Linq;

namespace CanvasDesktop.Workspace;

/// <summary>Scopes detached Kanban commands to regular projects on the active desktop.</summary>
internal sealed class KanbanService : IKanbanCommands
{
    private readonly WorkspaceDocument _document;
    private readonly Func<Guid> _activeDesktop;
    private readonly Func<bool> _save;
    private readonly Func<Guid> _newId;
    private readonly Func<DateTimeOffset> _utcNow;

    public KanbanService(
        WorkspaceDocument document,
        Func<Guid> activeDesktop,
        Func<bool> save,
        Func<Guid>? newId = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _activeDesktop = activeDesktop ?? throw new ArgumentNullException(nameof(activeDesktop));
        _save = save ?? throw new ArgumentNullException(nameof(save));
        _newId = newId ?? Guid.NewGuid;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public event Action? Changed;

    /// <summary>Increments on every successful in-memory board change so views know to refresh.</summary>
    public long Revision { get; private set; }

    public KanbanBoardView? GetBoard(Guid projectId)
        => FindProject(projectId) == null ? null : KanbanRules.ToView(FindBoard(projectId));

    public KanbanResult CreateTask(Guid projectId, KanbanTaskDraft draft, out Guid taskId)
        => CreateTaskAtStatus(projectId, draft, KanbanTaskStatus.Backlog, out taskId);

    public KanbanResult CreateTaskAtStatus(Guid projectId, KanbanTaskDraft draft, KanbanTaskStatus status, out Guid taskId, int? insertionIndex = null)
    {
        taskId = Guid.Empty;
        if (FindProject(projectId) == null) return ProjectNotFound();

        var board = FindBoard(projectId);
        var creatingBoard = board == null;
        if (creatingBoard)
            board = new KanbanBoard { Id = _newId(), ProjectId = projectId };
        var result = new KanbanBoardService(board!).CreateTaskAtStatus(draft, status, _newId(), _utcNow(), out taskId, insertionIndex);
        if (!result.Success) return result;
        if (creatingBoard) _document.KanbanBoards.Add(board!);
        return Persist(result);
    }

    public KanbanResult UpdateTask(
        Guid projectId,
        Guid taskId,
        KanbanTaskDraft draft,
        KanbanTaskStatus targetStatus)
    {
        if (FindProject(projectId) == null) return ProjectNotFound();
        var board = FindBoard(projectId);
        if (board == null) return KanbanResult.Failed(KanbanError.TaskNotFound, "The selected task no longer exists.");
        var result = new KanbanBoardService(board).UpdateTask(taskId, draft, targetStatus, _utcNow());
        return Persist(result);
    }

    public KanbanResult MoveTask(Guid projectId, Guid taskId, KanbanTaskStatus status, int insertionIndex)
    {
        if (FindProject(projectId) == null) return ProjectNotFound();
        var board = FindBoard(projectId);
        if (board == null) return KanbanResult.Failed(KanbanError.TaskNotFound, "The selected task no longer exists.");
        var result = new KanbanBoardService(board).MoveTask(taskId, status, insertionIndex, _utcNow(), out var changed);
        return changed ? Persist(result) : result;
    }

    public KanbanResult DeleteTask(Guid projectId, Guid taskId)
    {
        if (FindProject(projectId) == null) return ProjectNotFound();
        var board = FindBoard(projectId);
        if (board == null) return KanbanResult.Failed(KanbanError.TaskNotFound, "The selected task no longer exists.");
        var result = new KanbanBoardService(board).DeleteTask(taskId);
        return Persist(result);
    }

    private KanbanResult Persist(KanbanResult result)
    {
        if (!result.Success) return result;
        Revision++;
        bool saved = _save();
        Changed?.Invoke();
        return saved ? result : KanbanResult.Failed(KanbanError.PersistenceFailed,
            "The task change is in memory; not saved. Save the workspace to retry.");
    }

    private WorkspaceZone? FindProject(Guid projectId) => _document.Zones.FirstOrDefault(zone =>
        zone.Id == projectId && zone.DesktopId == _activeDesktop() && !zone.IsTemporaryArea && !zone.IsMission);

    private KanbanBoard? FindBoard(Guid projectId)
        => _document.KanbanBoards.FirstOrDefault(board => board.ProjectId == projectId);

    private static KanbanResult ProjectNotFound() => KanbanResult.Failed(KanbanError.ProjectNotFound,
        "The project is unavailable on this desktop. Reopen its board and try again.");
}
