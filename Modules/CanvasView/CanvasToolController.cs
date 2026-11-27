namespace CanvasDesktop.CanvasView;

public enum CanvasPointerButton { None, Left, Middle, Right }
[Flags]
public enum CanvasModifiers { None = 0, Shift = 1, Control = 2, Alt = 4 }
public enum CanvasCursor { Default, Crosshair, ResizeNorthWestSouthEast, ResizeNorthEastSouthWest, ResizeNorthSouth, ResizeEastWest, Move }
public enum CanvasInteractionKind { None, Tool, Pan, Window, WindowResize }

public readonly record struct CanvasPointer(int SurfaceId, CanvasPoint Position,
    CanvasPointerButton Button, CanvasModifiers Modifiers, CanvasViewTransform View)
{
    public CanvasPoint World => View.LocalToWorld(Position);
}

/// <summary>A tool receives data only. Capture, native windows and rendering belong to its host.</summary>
public interface ICanvasTool
{
    bool HasPendingInteraction { get; }
    bool PointerDown(CanvasPointer pointer);
    void PointerMove(CanvasPointer pointer);
    void PointerUp(CanvasPointer pointer);
    void Cancel();
    CanvasCursor CursorAt(CanvasPointer pointer) => CanvasCursor.Default;
}

/// <summary>
/// One pointer owner across tools and host navigation. The initiating surface and
/// button retain ownership until release/cancel; secondary input cannot steal it.
/// State clears before callbacks, so native capture-loss and reentrant commits are safe.
/// </summary>
public sealed class CanvasToolController
{
    private ICanvasTool? _tool;
    private ICanvasTool? _activeTool;
    private CanvasPointerButton _button;
    public CanvasInteractionKind Kind { get; private set; }
    public int? CapturedSurface { get; private set; }
    public bool Active => Kind != CanvasInteractionKind.None;
    public bool ToolHasPendingInteraction => (_activeTool ?? _tool)?.HasPendingInteraction == true;
    public bool HasPendingInteraction => Active || ToolHasPendingInteraction;

    public void SetTool(ICanvasTool? tool)
    {
        Cancel();
        _tool = tool;
    }

    /// <returns>True when a tool or existing owner consumes the down event.</returns>
    public bool TryBeginTool(CanvasPointer pointer) => TryBeginToolCore(pointer, _tool);

    public bool TryBeginTool(CanvasPointer pointer, ICanvasTool candidate) => TryBeginToolCore(pointer, candidate);

    private bool TryBeginToolCore(CanvasPointer pointer, ICanvasTool? candidate)
    {
        if (Active) return true;
        if (pointer.Button == CanvasPointerButton.None || candidate?.PointerDown(pointer) != true) return false;
        _activeTool = candidate;
        Begin(CanvasInteractionKind.Tool, pointer);
        return true;
    }

    public bool TryBeginNavigation(CanvasInteractionKind kind, CanvasPointer pointer)
    {
        if (kind is not (CanvasInteractionKind.Pan or CanvasInteractionKind.Window or CanvasInteractionKind.WindowResize))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (Active || pointer.Button == CanvasPointerButton.None) return false;
        Begin(kind, pointer);
        return true;
    }

    private void Begin(CanvasInteractionKind kind, CanvasPointer pointer)
    {
        Kind = kind; CapturedSurface = pointer.SurfaceId; _button = pointer.Button;
    }

    public bool OwnsSurface(int surfaceId) => Active && CapturedSurface == surfaceId;

    public bool OwnsTool(ICanvasTool tool) => ReferenceEquals(_activeTool, tool);

    public bool MoveTool(CanvasPointer pointer)
    {
        if (Kind != CanvasInteractionKind.Tool) return false;
        if (OwnsSurface(pointer.SurfaceId)) _activeTool!.PointerMove(pointer);
        return true;
    }

    public bool CompleteTool(CanvasPointer pointer)
    {
        if (Kind != CanvasInteractionKind.Tool) return false;
        if (MatchesRelease(pointer))
        {
            var tool = _activeTool!;
            ResetOwner();
            tool.PointerUp(pointer);
        }
        return true;
    }

    public CanvasInteractionKind EndNavigation(CanvasPointer pointer)
    {
        if (Kind is not (CanvasInteractionKind.Pan or CanvasInteractionKind.Window or CanvasInteractionKind.WindowResize) || !MatchesRelease(pointer))
            return CanvasInteractionKind.None;
        var kind = Kind;
        ResetOwner();
        return kind;
    }

    public CanvasCursor CursorAt(CanvasPointer pointer) => (_activeTool ?? _tool)?.CursorAt(pointer) ?? CanvasCursor.Default;

    public bool Cancel()
    {
        bool pending = HasPendingInteraction;
        var tool = _activeTool ?? _tool;
        ResetOwner();
        tool?.Cancel();
        return pending;
    }

    private bool MatchesRelease(CanvasPointer pointer) => OwnsSurface(pointer.SurfaceId) && pointer.Button == _button;
    private void ResetOwner()
    {
        _activeTool = null;
        Kind = CanvasInteractionKind.None; CapturedSurface = null; _button = CanvasPointerButton.None;
    }
}

/// <summary>Which tool owns a canvas press.</summary>
public enum CanvasPointerOwner { SelectionTool, AnnotationTool, ConnectionTool, ZoneTool }

/// <summary>
/// Press precedence for canvas select mode: a port dot wins over the selected note's edge
/// handle, which wins over a zone boundary gesture, which wins over plain selection.
/// Probes are only asked while their answer can still change the owner.
/// </summary>
public static class CanvasPointerRouting
{
    public static CanvasPointerOwner Select(AnnotationMode mode, bool control,
        Func<bool> connectionHandle, Func<bool> annotationHandle, Func<bool> zoneGesture)
    {
        if (mode is not (AnnotationMode.Navigate or AnnotationMode.Select)) return CanvasPointerOwner.AnnotationTool;
        if (mode == AnnotationMode.Select && !control)
        {
            if (connectionHandle()) return CanvasPointerOwner.ConnectionTool;
            if (annotationHandle()) return CanvasPointerOwner.AnnotationTool;
        }
        return zoneGesture() ? CanvasPointerOwner.ZoneTool : CanvasPointerOwner.SelectionTool;
    }
}

