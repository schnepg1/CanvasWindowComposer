using System;

namespace CanvasDesktop.Workspace;

internal interface IKanbanCommands
{
    event Action? Changed;
    KanbanBoardView? GetBoard(Guid projectId);
    KanbanResult CreateTask(Guid projectId, KanbanTaskDraft draft, out Guid taskId);
    KanbanResult UpdateTask(
        Guid projectId,
        Guid taskId,
        KanbanTaskDraft draft,
        KanbanTaskStatus targetStatus);
    KanbanResult DeleteTask(Guid projectId, Guid taskId);
}
