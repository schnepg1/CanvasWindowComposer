using System;
using CanvasDesktop.CanvasView;
using CanvasDesktop.Kanban;

namespace CanvasDesktop.Overlays;

/// <summary>One inline task card under the pointer, identified by its project area and task.</summary>
internal sealed record KanbanInlineCardHit(Guid ProjectId, Guid TaskId, string Title);

/// <summary>The resize grip of an inline board under the pointer, with the board's current size.</summary>
internal sealed record KanbanInlineResizeHit(Guid ProjectId, double Width, double Height);

/// <summary>Floating card shown while an inline task is dragged out of its board.</summary>
internal sealed record KanbanInlineDragPreview(Guid ProjectId, Guid TaskId, string Title, CanvasPoint World);

/// <summary>
/// Starts a drag from an inline Kanban task card, or a resize drag from the board's corner grip.
/// Releasing a card outside the board hands the drop to the host, which turns the task back
/// into a canvas text card. A resize reports the new size while the pointer moves.
/// </summary>
internal sealed class KanbanBoardDragTool(
    Func<CanvasPointer, KanbanInlineCardHit?> probeCard,
    Func<CanvasPointer, KanbanInlineResizeHit?> probeResize,
    Action<KanbanInlineCardHit, CanvasPoint> drop,
    Action<Guid, double, double> resize,
    Action resizeFinished) : ICanvasTool
{
    private const double DragThreshold = 4;
    private enum DragKind { None, Card, Resize }

    private DragKind _kind;
    private bool _resizeChanged;
    private KanbanInlineCardHit? _source;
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
        if (probeCard(pointer) is not { } hit) return false;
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
            Preview = new(hit.ProjectId, hit.TaskId, hit.Title, pointer.World);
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
        if (source is { } hit && preview != null) drop(hit, pointer.World);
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
        return probeCard(pointer) != null ? CanvasCursor.Move : CanvasCursor.Default;
    }
}
