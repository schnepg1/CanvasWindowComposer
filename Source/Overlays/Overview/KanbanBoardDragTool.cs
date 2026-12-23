using System;
using CanvasDesktop.CanvasView;
using CanvasDesktop.Kanban;

namespace CanvasDesktop.Overlays;

/// <summary>One inline task card under the pointer, identified by its project area and task.</summary>
internal sealed record KanbanInlineCardHit(Guid ProjectId, Guid TaskId, string Title);

/// <summary>Floating card shown while an inline task is dragged out of its board.</summary>
internal sealed record KanbanInlineDragPreview(Guid ProjectId, Guid TaskId, string Title, CanvasPoint World);

/// <summary>
/// Starts a drag from an inline Kanban task card. Releasing outside the board hands the
/// drop to the host, which turns the task back into a canvas text card.
/// </summary>
internal sealed class KanbanBoardDragTool(
    Func<CanvasPointer, KanbanInlineCardHit?> probe,
    Action<KanbanInlineCardHit, CanvasPoint> drop) : ICanvasTool
{
    private const double DragThreshold = 4;
    private KanbanInlineCardHit? _source;
    private CanvasPoint _start;
    private CanvasPoint _startPosition;
    private double _dpiX = 1, _dpiY = 1;

    public bool HasPendingInteraction => _source != null;
    public KanbanInlineDragPreview? Preview { get; private set; }

    public bool PointerDown(CanvasPointer pointer)
    {
        if (HasPendingInteraction || pointer.Button != CanvasPointerButton.Left
            || pointer.Modifiers != CanvasModifiers.None) return false;
        if (probe(pointer) is not { } hit) return false;
        _source = hit;
        _start = pointer.World;
        _startPosition = pointer.Position;
        _dpiX = pointer.View.DpiX;
        _dpiY = pointer.View.DpiY;
        Preview = null;
        return true;
    }

    public void PointerMove(CanvasPointer pointer)
    {
        if (_source is not { } hit) return;
        double dx = (pointer.Position.X - _startPosition.X) / _dpiX;
        double dy = (pointer.Position.Y - _startPosition.Y) / _dpiY;
        if (Preview != null || Math.Sqrt(dx * dx + dy * dy) >= DragThreshold)
            Preview = new(hit.ProjectId, hit.TaskId, hit.Title, pointer.World);
    }

    public void PointerUp(CanvasPointer pointer)
    {
        PointerMove(pointer);
        var source = _source;
        var preview = Preview;
        Cancel();
        if (source is { } hit && preview != null) drop(hit, pointer.World);
    }

    public void Cancel()
    {
        _source = null;
        Preview = null;
    }

    public CanvasCursor CursorAt(CanvasPointer pointer)
        => _source != null || probe(pointer) != null ? CanvasCursor.Move : CanvasCursor.Default;
}
