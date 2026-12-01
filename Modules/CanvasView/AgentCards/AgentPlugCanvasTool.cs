namespace CanvasDesktop.CanvasView;

public readonly record struct AgentPlugTrayGrab(CanvasPoint Origin, CanvasPoint Offset);

public readonly record struct AgentPlugDragSource(Guid DesktopId, Guid CardId, AgentPlugKind Kind,
    CanvasRect Bounds, AgentPlugSlotState? Slot, AgentPlugTrayGrab? TrayGrab = null)
{
    public CanvasPoint TrayOriginAt(CanvasPoint pointer) => TrayGrab is { Offset: var offset }
        ? new(pointer.X - offset.X, pointer.Y - offset.Y)
        : pointer;
}

public readonly record struct AgentPlugDragPreview(AgentPlugDragSource Source, CanvasPoint World);

public enum AgentPlugDropKind { Invalid, Canvas, Return }

public readonly record struct AgentPlugDrop(AgentPlugDropKind Kind, CanvasPoint World);

public sealed class AgentPlugCanvasTool(
    Func<CanvasPointer, AgentPlugDragSource?> probe,
    Func<AgentPlugDragSource, CanvasPointer, AgentPlugDrop> classify,
    Action<AgentPlugDragPreview, AgentPlugDrop> commit,
    Action<AgentPlugDragSource, CanvasPointer>? click = null) : ICanvasTool
{
    private const double DragThreshold = 4;
    private CanvasPoint _start;
    private double _dpiX, _dpiY;
    public AgentPlugDragSource? Source { get; private set; }
    public AgentPlugDragPreview? Preview { get; private set; }
    public bool HasPendingInteraction => Source != null;

    public bool PointerDown(CanvasPointer pointer)
    {
        if (HasPendingInteraction || pointer.Button != CanvasPointerButton.Left || pointer.Modifiers != CanvasModifiers.None)
            return false;
        if (probe(pointer) is not { } source) return false;
        Source = source;
        _start = pointer.Position;
        _dpiX = pointer.View.DpiX;
        _dpiY = pointer.View.DpiY;
        return true;
    }

    public void PointerMove(CanvasPointer pointer)
    {
        if (Source is not { } source) return;
        double dx = (pointer.Position.X - _start.X) / _dpiX;
        double dy = (pointer.Position.Y - _start.Y) / _dpiY;
        if (Preview != null || double.Hypot(dx, dy) >= DragThreshold)
            Preview = new(source, source.TrayOriginAt(pointer.World));
    }

    public void PointerUp(CanvasPointer pointer)
    {
        PointerMove(pointer);
        var source = Source;
        var preview = Preview;
        Cancel();
        if (preview is not { } drag)
        {
            if (source is { TrayGrab: null } socket) click?.Invoke(socket, pointer);
            return;
        }
        var drop = classify(drag.Source, pointer);
        if (drop.Kind != AgentPlugDropKind.Invalid) commit(drag, drop);
    }

    public CanvasCursor CursorAt(CanvasPointer pointer) => HasPendingInteraction ? CanvasCursor.Move : CanvasCursor.Default;

    public void Cancel()
    {
        Source = null;
        Preview = null;
    }
}
