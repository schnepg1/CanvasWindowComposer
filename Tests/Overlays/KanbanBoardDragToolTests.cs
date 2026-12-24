using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public class KanbanBoardDragToolTests
{
    [Fact]
    public void DropLineMatchesPositionAndDisappearsOnInvalidTargets()
    {
        var board = KanbanRules.ToView(KanbanTestData.Board(KanbanTestData.Task("One"), KanbanTestData.Task("Two")))!;
        Assert.True(KanbanInlineLayout.TryLayout(1000, 600, null, board, out var layout));
        var column = layout.Columns[0];
        var card = column.Cards.Last().Rect;
        var source = board.Tasks[0];
        KanbanDropTarget Resolve(double x) => KanbanDropTarget.Resolve(board.ProjectId, layout, x,
            card.Y + card.Height, board.ProjectId, source);
        var target = Resolve(card.X);
        Assert.Equal(1, target.InsertionIndex);
        Assert.Equal(card.Y + card.Height + KanbanInlineLayout.CardGap / 2, target.LineY);
        Assert.Null(Resolve(column.Rect.X + column.Rect.Width + 1).LineY);
        Assert.Null(Resolve(layout.Columns.Single(item => item.Status == KanbanTaskStatus.Running).Rect.X).LineY);
    }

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
