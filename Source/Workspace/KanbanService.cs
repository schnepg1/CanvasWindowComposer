using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop.Workspace;

/// <summary>Scopes detached Kanban commands to regular projects on the active desktop.</summary>
internal sealed class KanbanService : IKanbanCommands, IKanbanExecutionCommands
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

    public KanbanResult ExecutionTransition(Guid projectId, Guid taskId, KanbanTaskStatus targetStatus)
    {
        if (FindProject(projectId) == null) return ProjectNotFound();
        var board = FindBoard(projectId);
        if (board == null) return KanbanResult.Failed(KanbanError.TaskNotFound, "The selected task no longer exists.");
        var result = new KanbanBoardService(board).TransitionExecution(taskId, targetStatus, _utcNow());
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

    public IReadOnlyList<KanbanProjectInfo> ListProjects()
    {
        Guid desktop = _activeDesktop();
        var zones = _document.Zones
            .Where(zone => zone.DesktopId == desktop && !zone.IsTemporaryArea && !zone.IsMission)
            .OrderBy(zone => zone.Name, StringComparer.Ordinal)
            .ToList();

        var projects = new List<KanbanProjectInfo>(zones.Count);
        foreach (var zone in zones)
        {
            var board = FindBoard(zone.Id);
            var view = KanbanRules.ToView(board);
            int total = 0, ready = 0, running = 0, review = 0, done = 0, blocked = 0;
            if (view is not null)
            {
                foreach (var task in view.Tasks)
                {
                    total++;
                    switch (task.Status)
                    {
                        case KanbanTaskStatus.Ready: ready++; break;
                        case KanbanTaskStatus.Running: running++; break;
                        case KanbanTaskStatus.Review: review++; break;
                        case KanbanTaskStatus.Done: done++; break;
                        case KanbanTaskStatus.Blocked: blocked++; break;
                    }
                }
            }

            projects.Add(new KanbanProjectInfo(
                zone.Id, zone.Name, zone.ProjectFolderPath, board?.Id,
                total, ready, running, review, done, blocked));
        }

        return projects;
    }

    public Guid? ResolveProject(string? zoneIdOrFolder)
    {
        if (string.IsNullOrWhiteSpace(zoneIdOrFolder)) return null;
        string query = zoneIdOrFolder.Trim();

        if (Guid.TryParse(query, out Guid id))
            return FindProject(id)?.Id;

        // A regular project zone is also addressable by its canonical main-repo folder. The
        // per-task linked worktree (agent/<task>) is sidecar metadata and is NOT a project id.
        string? normalized = ZoneProjectFolder.NormalizeOrNull(query);
        if (normalized is null) return null;

        Guid desktop = _activeDesktop();
        foreach (var zone in _document.Zones)
        {
            if (zone.DesktopId != desktop || zone.IsTemporaryArea || zone.IsMission) continue;
            string? zoneFolder = ZoneProjectFolder.NormalizeOrNull(zone.ProjectFolderPath);
            if (zoneFolder is not null && string.Equals(zoneFolder, normalized, StringComparison.OrdinalIgnoreCase))
                return zone.Id;
        }

        return null;
    }

    private static KanbanResult ProjectNotFound() => KanbanResult.Failed(KanbanError.ProjectNotFound,
        "The project is unavailable on this desktop. Reopen its board and try again.");
}
