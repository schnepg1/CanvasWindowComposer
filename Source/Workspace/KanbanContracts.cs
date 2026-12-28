using System;
using System.Collections.Generic;

namespace CanvasDesktop.Workspace;

internal interface IKanbanCommands
{
    event Action? Changed;
    KanbanBoardView? GetBoard(Guid projectId);
    KanbanResult CreateTask(Guid projectId, KanbanTaskDraft draft, out Guid taskId);
    KanbanResult CreateTaskAtStatus(Guid projectId, KanbanTaskDraft draft, KanbanTaskStatus status, out Guid taskId, int? insertionIndex = null);
    KanbanResult MoveTask(Guid projectId, Guid taskId, KanbanTaskStatus status, int insertionIndex);
    KanbanResult UpdateTask(
        Guid projectId,
        Guid taskId,
        KanbanTaskDraft draft,
        KanbanTaskStatus targetStatus);
    KanbanResult DeleteTask(Guid projectId, Guid taskId);
}

/// <summary>
/// Privileged agent-execution surface. Kept separate from <see cref="IKanbanCommands"/> so the
/// manual WPF/UI contract and its consumers/fakes are not widened: only the agent control plane
/// (named-pipe host) enters/leaves Running and resolves projects by zone id or canonical folder.
/// </summary>
internal interface IKanbanExecutionCommands
{
    KanbanResult ExecutionTransition(Guid projectId, Guid taskId, KanbanTaskStatus targetStatus);
    IReadOnlyList<KanbanProjectInfo> ListProjects();
    Guid? ResolveProject(string? zoneIdOrFolder);
}

internal sealed record KanbanProjectInfo(
    Guid ProjectId,
    string Name,
    string? Folder,
    Guid? BoardId,
    int Total,
    int Ready,
    int Running,
    int Review,
    int Done,
    int Blocked);
