using System;
using System.Linq;
using CanvasDesktop.CanvasView;
using CanvasDesktop.Kanban;

namespace CanvasDesktop.Overlays;

internal enum KanbanInlineAction { EditTask, AddTask, OpenBoard, ToggleBoard }

internal sealed record KanbanInlineHit(Guid ProjectId, KanbanInlineAction Action, KanbanTaskStatus Status,
    Guid TaskId = default, string Title = "")
{
    public static KanbanInlineHit? At(Guid projectId, KanbanInlineBoard layout, double x, double y)
    {
        if (layout.FindColumn(x, y) is not { } column) return null;
        if (column.AddButton?.Contains(x, y) == true)
            return new(projectId, KanbanInlineAction.AddTask, column.Status);
        if (column.OverflowButton?.Contains(x, y) == true)
            return new(projectId, KanbanInlineAction.OpenBoard, column.Status);
        return layout.FindTask(x, y) is { } card
            ? new(projectId, KanbanInlineAction.EditTask, card.Status, card.TaskId, card.Title) : null;
    }
}

/// <summary>The resize grip of an inline board under the pointer, with the board's current size.</summary>
internal sealed record KanbanInlineResizeHit(Guid ProjectId, double Width, double Height);

/// <summary>One resolution for hover and release, including board chrome that cannot accept drops.</summary>
internal sealed record KanbanDropTarget(Guid ProjectId, KanbanInlineColumn? Column, string? Error,
    int InsertionIndex = 0, double? LineY = null)
{
    internal static KanbanDropTarget Resolve(Guid projectId, KanbanInlineBoard layout, double x, double y,
        Guid? sourceProject = null, KanbanTaskView? task = null)
    {
        var column = layout.FindColumn(x, y);
        string? error = column switch
        {
            null => "Drop inside a task column.",
            _ when sourceProject != null && sourceProject != projectId => "Move tasks within their own project.",
            _ when sourceProject != null && task == null => "The selected task no longer exists.",
            _ when task?.Status == KanbanTaskStatus.Running || column.Status == KanbanTaskStatus.Running
                => "Running is reserved for execution.",
            _ when task == null || task.Status == column.Status => null,
            _ when !KanbanRules.AllowedTransitions(task.Status).Contains(column.Status)
                => $"A task cannot move directly from {task.Status} to {column.Status}.",
            _ when column.Status == KanbanTaskStatus.Ready && task.UnmetDependencyIds.Count > 0
                => "Every prerequisite must be Done before the task can enter Ready.",
            _ => null
        };
        if (error != null || column == null) return new(projectId, column, error);
        var insertion = column.InsertionAt(y, task?.Id);
        return new(projectId, column, null, insertion.Index, insertion.LineY);
    }

    internal string? Move(IKanbanCommands commands, KanbanTaskView task)
    {
        if (Error != null || Column == null) return Error;
        return commands.MoveTask(ProjectId, task.Id, Column.Status, InsertionIndex).Message;
    }
}

/// <summary>Floating card shown while an inline task is dragged out of its board.</summary>
internal sealed record KanbanInlineDragPreview(Guid ProjectId, Guid TaskId, string Title, CanvasPointer Pointer)
{
    public CanvasPoint World => Pointer.World;
}

/// <summary>
/// Routes task clicks, column actions, task drags and board resizes. The host resolves drop targets.
/// </summary>
internal sealed class KanbanBoardDragTool(
    Func<CanvasPointer, KanbanInlineHit?> probeHit,
    Func<CanvasPointer, KanbanInlineResizeHit?> probeResize,
    Action<KanbanInlineHit> click,
    Action<KanbanInlineHit, CanvasPointer> drop,
    Action<Guid, double, double> resize,
    Action resizeFinished) : ICanvasTool
{
    private const double DragThreshold = 4;
    private enum DragKind { None, Card, Resize }

    private DragKind _kind;
    private bool _resizeChanged;
    private KanbanInlineHit? _source;
    private Guid _resizeZone;
    private double _resizeWidth, _resizeHeight;
    private CanvasPoint _start;
    private CanvasPoint _startPosition;
    private double _dpiX = 1, _dpiY = 1;

    public bool HasPendingInteraction => _kind != DragKind.None;
    public KanbanInlineDragPreview? Preview { get; private set; }

    public bool PointerDown(CanvasPointer pointer)
    {
        if (HasPendingInteraction || pointer.Button != CanvasPointerButton.Left
            || pointer.Modifiers != CanvasModifiers.None) return false;
        Preview = null;
        if (probeResize(pointer) is { } resizeHit)
        {
            _kind = DragKind.Resize;
            _resizeChanged = false;
            _resizeZone = resizeHit.ProjectId;
            _resizeWidth = resizeHit.Width;
            _resizeHeight = resizeHit.Height;
            _start = pointer.World;
            return true;
        }
        if (probeHit(pointer) is not { } hit) return false;
        _kind = DragKind.Card;
        _source = hit;
        _start = pointer.World;
        _startPosition = pointer.Position;
        _dpiX = pointer.View.DpiX;
        _dpiY = pointer.View.DpiY;
        return true;
    }

    public void PointerMove(CanvasPointer pointer)
    {
        if (_kind == DragKind.Resize)
        {
            double width = _resizeWidth + (pointer.World.X - _start.X);
            double height = _resizeHeight + (pointer.World.Y - _start.Y);
            _resizeChanged = true;
            resize(_resizeZone, width, height);
            return;
        }
        if (_kind != DragKind.Card || _source is not { } hit) return;
        double dx = (pointer.Position.X - _startPosition.X) / _dpiX;
        double dy = (pointer.Position.Y - _startPosition.Y) / _dpiY;
        if (Preview != null || Math.Sqrt(dx * dx + dy * dy) >= DragThreshold)
        {
            if (hit.Action != KanbanInlineAction.EditTask) { Cancel(); return; }
            Preview = new(hit.ProjectId, hit.TaskId, hit.Title, pointer);
        }
    }

    public void PointerUp(CanvasPointer pointer)
    {
        if (_kind == DragKind.Resize)
        {
            PointerMove(pointer);
            Cancel();
            return;
        }
        PointerMove(pointer);
        var source = _source;
        var preview = Preview;
        Cancel();
        if (source == null) return;
        if (preview != null) drop(source, pointer);
        else if (probeHit(pointer) == source) click(source);
    }

    public void Cancel()
    {
        bool resized = _kind == DragKind.Resize && _resizeChanged;
        _kind = DragKind.None;
        _source = null;
        _resizeZone = Guid.Empty;
        _resizeChanged = false;
        Preview = null;
        if (resized) resizeFinished();
    }

    public CanvasCursor CursorAt(CanvasPointer pointer)
    {
        if (_kind == DragKind.Resize) return CanvasCursor.ResizeNorthWestSouthEast;
        if (_kind == DragKind.Card) return CanvasCursor.Move;
        if (probeResize(pointer) != null) return CanvasCursor.ResizeNorthWestSouthEast;
        return probeHit(pointer)?.Action == KanbanInlineAction.EditTask ? CanvasCursor.Move : CanvasCursor.Default;
    }
}
