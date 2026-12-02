using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentContextRadiusSessionTests
{
    private static readonly CanvasViewTransform View = new(0, 0, 1, new(0, 0, 1920, 1080));
    private static readonly AgentPlugSlotState Empty = new(AgentPlugKind.Context, true, new(400, 100));

    [Fact]
    public void DefaultAndLegacySelectionUseClampedDraftGeometry()
    {
        var session = Create(Empty);
        Assert.Equal(new CanvasPoint(-250, 400), session.Center);
        Assert.Equal(600, session.Radius);
        var old = Empty with { ContextCenter = new(-500, -25), ContextRadius = 95_000 };
        session = Create(old);
        Assert.Equal(old.ContextCenter, session.Center);
        Assert.Equal(8000, session.Radius);
        Assert.Equal(old, session.OriginalSlot);
        Assert.Equal(120, Create(old with { ContextRadius = 2 }).Radius);
        Assert.Equal(new CanvasPoint(-250, 400), Create(old with { ContextCenter = new(1e15, 0) }).Center);
    }

    [Fact]
    public void WheelNotchesAndArrowsUseTheSameFractionalScaleAndClamp()
    {
        var session = Create(Empty);
        Assert.True(session.AdjustRadius(0.5));
        Assert.Equal(600 * Math.Sqrt(1.1), session.Radius, 9);
        Assert.True(session.AdjustRadius(1));
        Assert.Equal(600 * Math.Pow(1.1, 1.5), session.Radius, 9);
        Assert.True(session.AdjustRadius(-1.5));
        Assert.Equal(600, session.Radius, 9);
        Assert.True(session.AdjustRadius(-1000));
        Assert.Equal(120, session.Radius);
        Assert.False(session.AdjustRadius(-1));
        Assert.True(session.AdjustRadius(10_000));
        Assert.Equal(8000, session.Radius);
        Assert.False(session.AdjustRadius(1));
    }

    [Fact]
    public void CapturedHandleDragKeepsTheGrabOffsetAndIgnoresInvalidPoints()
    {
        var session = Create(Empty, pointer => pointer.Position.Y < 0 ? null
            : new(pointer.Position.X >= 0 ? 0 : 1, pointer.Position, OnHandle: pointer.Position is { X: -248, Y: 396 }));
        var controller = new CanvasToolController();
        Assert.True(controller.TryBeginTool(Pointer(-248, 396), session));
        Assert.Equal(new CanvasPoint(-250, 400), session.Center);
        controller.MoveTool(Pointer(420, 240));
        Assert.Equal(new CanvasPoint(418, 244), session.Center);
        controller.MoveTool(Pointer(-910, 260));
        Assert.Equal(new CanvasPoint(-912, 264), session.Center);
        controller.MoveTool(Pointer(-25, -25));
        Assert.Equal(new CanvasPoint(-912, 264), session.Center);
        controller.CompleteTool(Pointer(1e15, 1e15));
        Assert.Equal(new CanvasPoint(10_000_000, 10_000_000), session.Center);
        Assert.False(controller.Active);
        Assert.False(session.HasPendingInteraction);
        Assert.True(controller.TryBeginTool(Pointer(700, 310), session));
        Assert.Equal(new CanvasPoint(700, 310), session.Center);
        Assert.True(controller.Cancel());
        Assert.False(session.IsDraggingCenter);
    }

    [Fact]
    public void PanelRequiresMatchingLeftReleaseFromTheSamePassAndClearsOwnershipBeforeAction()
    {
        var actions = new List<AgentContextPanelHit>();
        var tools = new CanvasToolController();
        var session = Create(Empty, pointer => new((int)pointer.Position.Y, pointer.Position,
            (AgentContextPanelHit)(int)pointer.Position.X), hit =>
        {
            Assert.False(tools.Active);
            actions.Add(hit);
        });
        var confirm = Pointer((int)AgentContextPanelHit.Confirm, 1);
        var cancel = Pointer((int)AgentContextPanelHit.Cancel, 1);
        Assert.False(tools.TryBeginTool(Pointer((int)AgentContextPanelHit.Panel, 1), session));
        Assert.False(tools.TryBeginTool(confirm with { Modifiers = CanvasModifiers.Control }, session));
        Assert.True(tools.TryBeginTool(confirm, session));
        tools.CompleteTool(confirm with { Button = CanvasPointerButton.Right });
        Assert.True(tools.Active);
        tools.CompleteTool(confirm with { Position = confirm.Position with { Y = 2 } });
        Assert.False(tools.Active);
        Assert.True(tools.TryBeginTool(confirm, session));
        tools.CompleteTool(cancel);
        Assert.True(tools.TryBeginTool(confirm, session));
        Assert.True(tools.Cancel());
        tools.CompleteTool(confirm);
        Assert.Empty(actions);
        Assert.True(tools.TryBeginTool(confirm, session));
        tools.CompleteTool(confirm);
        tools.CompleteTool(confirm);
        Assert.True(tools.TryBeginTool(cancel, session));
        tools.CompleteTool(cancel);
        Assert.Equal(new[] { AgentContextPanelHit.Confirm, AgentContextPanelHit.Cancel }, actions);
    }

    private static CanvasPointer Pointer(double x, double y) =>
        new(0, new(x, y), CanvasPointerButton.Left, CanvasModifiers.None, View);

    private static AgentContextRadiusSession Create(AgentPlugSlotState slot,
        Func<CanvasPointer, AgentContextPointerTarget?>? project = null, Action<AgentContextPanelHit>? activate = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), slot, new(-250, 400),
            project ?? (pointer => new(pointer.SurfaceId, pointer.World)), activate ?? (_ => { }));
}
