using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public class KanbanBoardDragToolTests
{
    [Fact]
    public void ClickDragAndCancelAreDistinctAtHighDpi()
    {
        var hit = new KanbanInlineHit(Guid.NewGuid(), KanbanInlineAction.EditTask,
            KanbanTaskStatus.Ready, Guid.NewGuid(), "Task");
        int clicks = 0, drops = 0, saves = 0;
        var tool = new KanbanBoardDragTool(_ => hit,
            pointer => pointer.Position.Y > 0 ? new(hit.ProjectId, 600, 300) : null,
            _ => clicks++, (_, _) => drops++, (_, _, _) => { }, () => saves++);
        var down = new CanvasPointer(0, default, CanvasPointerButton.Left, CanvasModifiers.None,
            new(0, 0, 0.5, new(0, 0, 1280, 720), 2, 2));
        var moved = down with { Position = new(8, 0) };
        Assert.True(tool.PointerDown(down));
        tool.PointerUp(down with { Position = new(7, 0) });
        Assert.True(tool.PointerDown(down));
        tool.PointerMove(moved);
        Assert.Equal(new CanvasPoint(16, 0), tool.Preview!.World);
        tool.Cancel();
        Assert.Null(tool.Preview);
        Assert.True(tool.PointerDown(down));
        tool.PointerUp(moved);
        Assert.Null(tool.Preview);
        Assert.True(tool.PointerDown(down with { Position = new(1, 1) }));
        tool.PointerUp(moved);
        hit = hit with { Action = KanbanInlineAction.AddTask };
        Assert.True(tool.PointerDown(down));
        tool.PointerUp(moved);
        Assert.Equal(1, clicks);
        Assert.Equal(1, drops);
        Assert.Equal(1, saves);
        Assert.False(tool.HasPendingInteraction);
    }
}
