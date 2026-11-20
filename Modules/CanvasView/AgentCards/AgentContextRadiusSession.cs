namespace CanvasDesktop.CanvasView;

public enum AgentContextPanelHit { None, Panel, Confirm, Cancel }

public readonly record struct AgentContextPointerTarget(
    int SurfaceId, CanvasPoint World, AgentContextPanelHit PanelHit = AgentContextPanelHit.None, bool OnHandle = false);

public sealed class AgentContextRadiusSession : ICanvasTool
{
    public const double MinimumRadius = 120;
    public const double MaximumRadius = 8000;
    public const double DefaultRadius = 600;
    private const double WorldLimit = 10_000_000;
    private enum Gesture { None, Center, Confirm, Cancel }

    private readonly Func<CanvasPointer, AgentContextPointerTarget?> _project;
    private readonly Action<AgentContextPanelHit> _activate;
    private Gesture _gesture;
    private CanvasPoint _grabOffset;
    private int _startSurface;

    public AgentContextRadiusSession(Guid ownerCardId, Guid desktopId, AgentPlugSlotState originalSlot,
        CanvasPoint defaultCenter, Func<CanvasPointer, AgentContextPointerTarget?> project,
        Action<AgentContextPanelHit> activate)
    {
        OwnerCardId = ownerCardId;
        DesktopId = desktopId;
        OriginalSlot = originalSlot;
        Center = originalSlot.ContextCenter is { } center && AnnotationDocument.ValidPoint(center)
            ? center : ClampCenter(defaultCenter);
        Radius = ReadRadius(originalSlot.ContextRadius);
        _project = project;
        _activate = activate;
    }

    public Guid OwnerCardId { get; }
    public Guid DesktopId { get; }
    public AgentPlugSlotState OriginalSlot { get; }
    public CanvasPoint Center { get; private set; }
    public double Radius { get; private set; }
    public bool HasPendingInteraction => _gesture != Gesture.None;
    public bool IsDraggingCenter => _gesture == Gesture.Center;

    public static double ReadRadius(double? radius) => radius is { } value && double.IsFinite(value) && value > 0
        ? Math.Clamp(value, MinimumRadius, MaximumRadius) : DefaultRadius;

    public bool AdjustRadius(double steps)
    {
        if (!double.IsFinite(steps)) return false;
        double next = Math.Clamp(Radius * Math.Pow(1.1, steps), MinimumRadius, MaximumRadius);
        if (next == Radius) return false;
        Radius = next;
        return true;
    }

    public bool PointerDown(CanvasPointer pointer)
    {
        if (HasPendingInteraction || pointer.Button != CanvasPointerButton.Left || pointer.Modifiers != CanvasModifiers.None
            || _project(pointer) is not { } target) return false;

        _gesture = target.PanelHit switch
        {
            AgentContextPanelHit.Confirm => Gesture.Confirm,
            AgentContextPanelHit.Cancel => Gesture.Cancel,
            AgentContextPanelHit.None when HasFiniteCoordinates(target.World) => Gesture.Center,
            _ => Gesture.None
        };
        _startSurface = target.SurfaceId;
        if (IsDraggingCenter)
        {
            _grabOffset = target.OnHandle ? new(Center.X - target.World.X, Center.Y - target.World.Y) : default;
            MoveCenter(target.World);
        }
        return HasPendingInteraction;
    }

    public void PointerMove(CanvasPointer pointer)
    {
        if (IsDraggingCenter && _project(pointer) is { PanelHit: AgentContextPanelHit.None } target)
            MoveCenter(target.World);
    }

    public void PointerUp(CanvasPointer pointer)
    {
        if (pointer.Button != CanvasPointerButton.Left || !HasPendingInteraction) return;
        PointerMove(pointer);
        var gesture = _gesture;
        Cancel();
        if (gesture is not (Gesture.Confirm or Gesture.Cancel) || pointer.Modifiers != CanvasModifiers.None
            || _project(pointer) is not { } target || target.SurfaceId != _startSurface) return;

        if (gesture == Gesture.Confirm && target.PanelHit == AgentContextPanelHit.Confirm
            || gesture == Gesture.Cancel && target.PanelHit == AgentContextPanelHit.Cancel)
            _activate(target.PanelHit);
    }

    public void Cancel()
    {
        _gesture = Gesture.None;
        _grabOffset = default;
    }

    private void MoveCenter(CanvasPoint world)
    {
        if (HasFiniteCoordinates(world))
            Center = ClampCenter(new(world.X + _grabOffset.X, world.Y + _grabOffset.Y));
    }

    private static bool HasFiniteCoordinates(CanvasPoint point) => double.IsFinite(point.X) && double.IsFinite(point.Y);

    private static CanvasPoint ClampCenter(CanvasPoint point) => HasFiniteCoordinates(point)
        ? new(Math.Clamp(point.X, -WorldLimit, WorldLimit), Math.Clamp(point.Y, -WorldLimit, WorldLimit))
        : default;
}
