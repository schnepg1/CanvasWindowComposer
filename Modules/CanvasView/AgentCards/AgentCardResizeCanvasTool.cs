namespace CanvasDesktop.CanvasView;

public enum AgentCardResizeCorner { TopLeft, TopRight, BottomRight, BottomLeft }

/// <summary>The card and the corner that a manual resize starts on.</summary>
public readonly record struct AgentCardResizeTarget(Guid CardId, CanvasRect Bounds, AgentCardResizeCorner Corner);

/// <summary>Pure corner math for a manual agent-card resize. The opposite corner stays fixed.</summary>
public static class AgentCardResizeGeometry
{
    // A card never shrinks below the established minimum card box, and small cards may grow.
    public const double MinimumCardWidth = 160;
    public const double MinimumCardHeight = 50;

    public static bool TryResize(CanvasRect original, AgentCardResizeCorner corner, double dx, double dy, out CanvasRect bounds)
    {
        bounds = original;
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) return false;
        bool left = corner is AgentCardResizeCorner.TopLeft or AgentCardResizeCorner.BottomLeft;
        bool top = corner is AgentCardResizeCorner.TopLeft or AgentCardResizeCorner.TopRight;
        double width = Math.Max(Math.Min(MinimumCardWidth, original.Width), original.Width + (left ? -dx : dx));
        double height = Math.Max(Math.Min(MinimumCardHeight, original.Height), original.Height + (top ? -dy : dy));
        if (!double.IsFinite(width) || !double.IsFinite(height) || width < 1 || height < 1) return false;
        bounds = new CanvasRect(left ? original.Right - width : original.X, top ? original.Bottom - height : original.Y, width, height);
        return true;
    }

    public static CanvasCursor CursorFor(AgentCardResizeCorner corner) => corner switch
    {
        AgentCardResizeCorner.TopLeft or AgentCardResizeCorner.BottomRight => CanvasCursor.ResizeNorthWestSouthEast,
        _ => CanvasCursor.ResizeNorthEastSouthWest
    };
}

/// <summary>
/// One pointer owner for a manual card resize. Press captures the corner, every move previews the
/// new box, and the release commits once so a whole drag is a single undo step.
/// </summary>
public sealed class AgentCardResizeCanvasTool(
    Func<CanvasPointer, AgentCardResizeTarget?> probe,
    Action<AgentCardResizeTarget, CanvasRect?> preview,
    Action<AgentCardResizeTarget, CanvasRect> commit) : ICanvasTool
{
    private CanvasPoint _start;

    public AgentCardResizeTarget? Target { get; private set; }
    public CanvasRect? Preview { get; private set; }
    public bool HasPendingInteraction => Target != null;

    public bool PointerDown(CanvasPointer pointer)
    {
        if (HasPendingInteraction || pointer.Button != CanvasPointerButton.Left || pointer.Modifiers != CanvasModifiers.None)
            return false;
        if (probe(pointer) is not { } target) return false;
        Target = target;
        Preview = target.Bounds;
        _start = pointer.World;
        return true;
    }

    public void PointerMove(CanvasPointer pointer)
    {
        if (Target is not { } target) return;
        if (!AgentCardResizeGeometry.TryResize(target.Bounds, target.Corner,
            pointer.World.X - _start.X, pointer.World.Y - _start.Y, out var bounds)) return;
        if (Preview is { } current && current == bounds) return;
        Preview = bounds;
        preview(target, bounds);
    }

    public void PointerUp(CanvasPointer pointer)
    {
        PointerMove(pointer);
        var target = Target;
        var bounds = Preview;
        Cancel();
        if (target is { } start && bounds is { } resized && resized != start.Bounds) commit(start, resized);
    }

    public CanvasCursor CursorAt(CanvasPointer pointer) =>
        Target is { } target ? AgentCardResizeGeometry.CursorFor(target.Corner) : CanvasCursor.Default;

    public void Cancel()
    {
        var target = Target;
        Target = null;
        Preview = null;
        if (target is { } cancelled) preview(cancelled, null);
    }
}
