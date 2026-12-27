using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public class KanbanInlineLayoutTests
{
    [Fact]
    public void InsertionPointsExcludeDraggedCardAndStopBeforeHiddenTasks()
    {
        var board = KanbanRules.ToView(KanbanTestData.Board(
            Enumerable.Range(0, 25).Select(n => KanbanTestData.Task($"Item {n}")).ToArray()))!;
        Assert.True(KanbanInlineLayout.TryLayout(1000, 600, new(520, 220), board, out var layout));
        var column = layout.Columns[0];
        Assert.True(column.HiddenTaskCount > 0);
        var first = column.Cards.First();
        var last = column.Cards.Last();
        var middle = column.Cards[1].Rect;
        Assert.Equal(0, column.InsertionAt(first.Rect.Y, last.TaskId).Index);
        Assert.Equal(1, column.InsertionAt(middle.Y, last.TaskId).Index);
        Assert.Equal(1, column.InsertionAt(middle.Y + middle.Height / 2, first.TaskId).Index);
        var end = column.InsertionAt(column.Rect.Y + column.Rect.Height - 1, first.TaskId);
        Assert.Equal(column.Cards.Count - 1, end.Index);
        Assert.True(end.LineY < column.OverflowButton!.Value.Y);
        Assert.Equal(column.Cards.Count, column.InsertionAt(end.LineY, null).Index);
    }

    [Fact]
    public void ColumnHitsRespectGapsGripAndInlineActions()
    {
        var tasks = Enumerable.Range(0, 20).Select(i => KanbanTestData.Task($"Item {i}", KanbanTaskStatus.Archived)).ToArray();
        var board = KanbanRules.ToView(KanbanTestData.Board(tasks))!;
        Assert.True(KanbanInlineLayout.TryLayout(900, 600, new(520, 220), board, out var layout));
        Assert.Null(layout.FindColumn(layout.ResizeHandle.X, layout.ResizeHandle.Y));
        foreach (var column in layout.Columns)
        {
            Assert.Same(column, layout.FindColumn(column.Rect.X, column.Rect.Y));
            Assert.Null(layout.FindColumn(column.Rect.X + column.Rect.Width + 1, column.Rect.Y));
            if (column.Status == KanbanTaskStatus.Running) Assert.Null(column.AddButton);
            else
            {
                var add = column.AddButton!.Value;
                var hit = KanbanInlineHit.At(board.ProjectId, layout, add.X, add.Y);
                Assert.Equal(KanbanInlineAction.AddTask, hit!.Action);
                Assert.Equal(column.Status, hit.Status);
            }
        }
        var archived = layout.Columns.Last();
        var more = archived.OverflowButton!.Value;
        Assert.Equal(KanbanInlineAction.OpenBoard, KanbanInlineHit.At(board.ProjectId, layout, more.X, more.Y)!.Action);
        var card = archived.Cards.First();
        Assert.Equal(card.TaskId, KanbanInlineHit.At(board.ProjectId, layout, card.Rect.X, card.Rect.Y)!.TaskId);
    }

    [Theory]
    [InlineData(KanbanInlineLayout.MinimumZoneWidth - 1, KanbanInlineLayout.MinimumZoneHeight)]
    [InlineData(KanbanInlineLayout.MinimumZoneWidth, KanbanInlineLayout.MinimumZoneHeight - 1)]
    [InlineData(400, 300)]
    public void BoardIsHiddenBelowTheMinimumZoneSize(double width, double height)
    {
        Assert.False(KanbanInlineLayout.ZoneFits(width, height));
        Assert.False(KanbanInlineLayout.TryLayout(width, height, null, null, out _));
    }

    [Fact]
    public void EmptyProjectZoneAtMinimumSizeStillShowsTheStandardColumns()
    {
        Assert.True(KanbanInlineLayout.TryLayout(KanbanInlineLayout.MinimumZoneWidth,
            KanbanInlineLayout.MinimumZoneHeight, null, null, out var layout));
        Assert.Equal(new[]
        {
            KanbanTaskStatus.Backlog, KanbanTaskStatus.Ready, KanbanTaskStatus.Running,
            KanbanTaskStatus.Review, KanbanTaskStatus.Done, KanbanTaskStatus.Blocked
        }, layout.Columns.Select(column => column.Status));
        Assert.All(layout.Columns, column =>
        {
            Assert.Empty(column.Cards);
            Assert.Equal(0, column.HiddenTaskCount);
            Assert.True(column.Rect.X >= layout.Area.X);
            Assert.True(column.Rect.X + column.Rect.Width <= layout.Area.X + layout.Area.Width + 0.001);
            Assert.True(column.Rect.Y >= layout.Area.Y);
            Assert.True(column.Rect.Y + column.Rect.Height <= layout.Area.Y + layout.Area.Height + 0.001);
            Assert.True(column.HeaderRect.X >= column.Rect.X);
            Assert.True(column.HeaderRect.X + column.HeaderRect.Width <= column.Rect.X + column.Rect.Width + 0.001);
        });
        Assert.Null(layout.FindTask(layout.Area.X, layout.Area.Y));
    }

    [Fact]
    public void CardsStayInsideTheirColumnAndHitTestingReturnsTheTask()
    {
        var backlog = KanbanTestData.Task("Backlog task", KanbanTaskStatus.Backlog);
        var done = KanbanTestData.Task("Done task", KanbanTaskStatus.Done);
        var archived = KanbanTestData.Task("Archived task", KanbanTaskStatus.Archived);
        var view = KanbanRules.ToView(KanbanTestData.Board(backlog, done, archived))!;
        Assert.True(KanbanInlineLayout.TryLayout(1200, 600, null, view, out var layout));
        Assert.Contains(layout.Columns, column => column.Status == KanbanTaskStatus.Archived);
        var backlogColumn = layout.Columns.Single(column => column.Status == KanbanTaskStatus.Backlog);
        var card = Assert.Single(backlogColumn.Cards);
        Assert.Equal(backlog.Id, card.TaskId);
        Assert.Equal("Backlog task", card.Title);
        Assert.True(card.Rect.X >= backlogColumn.Rect.X);
        Assert.True(card.Rect.X + card.Rect.Width <= backlogColumn.Rect.X + backlogColumn.Rect.Width + 0.001);
        Assert.True(card.Rect.Y >= backlogColumn.HeaderRect.Y + KanbanInlineLayout.HeaderHeight);
        Assert.Equal(card, layout.FindTask(card.Rect.X + 1, card.Rect.Y + 1));
        Assert.Null(layout.FindTask(layout.Area.X - 5, layout.Area.Y - 5));

        var standard = KanbanRules.ToView(KanbanTestData.Board(backlog, done))!;
        Assert.True(KanbanInlineLayout.TryLayout(1200, 600, null, standard, out var withoutArchived));
        Assert.DoesNotContain(withoutArchived.Columns, column => column.Status == KanbanTaskStatus.Archived);
    }

    [Fact]
    public void OverflowTasksAreCountedAndNeverDrawnOutsideTheColumn()
    {
        var tasks = Enumerable.Range(0, 60).Select(index => KanbanTestData.Task("Task " + index)).ToArray();
        var view = KanbanRules.ToView(KanbanTestData.Board(tasks))!;
        Assert.True(KanbanInlineLayout.TryLayout(KanbanInlineLayout.MinimumZoneWidth,
            KanbanInlineLayout.MinimumZoneHeight, null, view, out var layout));
        var backlog = layout.Columns.Single(column => column.Status == KanbanTaskStatus.Backlog);
        Assert.NotEmpty(backlog.Cards);
        Assert.True(backlog.HiddenTaskCount > 0);
        Assert.Equal(tasks.Length, backlog.Cards.Count + backlog.HiddenTaskCount);
        Assert.All(backlog.Cards, card =>
            Assert.True(card.Rect.Y + card.Rect.Height <= backlog.Rect.Y + backlog.Rect.Height + 0.001));
        Assert.True(KanbanInlineLayout.OverflowY(backlog) + KanbanInlineLayout.OverflowHeight
            <= backlog.Rect.Y + backlog.Rect.Height + 0.001);
    }

    [Fact]
    public void CardsUseCreationTimeThenStableIdOrder()
    {
        var first = KanbanTestData.Task("First", id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var second = KanbanTestData.Task("Second", id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var earliest = KanbanTestData.Task("Earliest", id: Guid.Parse("00000000-0000-0000-0000-000000000003"));
        earliest.CreatedAtUtc = earliest.UpdatedAtUtc = KanbanTestData.Utc.AddMinutes(-1);
        var view = KanbanRules.ToView(KanbanTestData.Board(first, earliest, second))!;
        Assert.True(KanbanInlineLayout.TryLayout(1200, 600, null, view, out var layout));
        var backlog = layout.Columns.Single(column => column.Status == KanbanTaskStatus.Backlog);
        Assert.Equal(new[] { "Earliest", "First", "Second" }, backlog.Cards.Select(card => card.Title));
    }

    [Fact]
    public void TextCardBecomesTaskWithFirstLineTitleAndRemainingLinesAsDescription()
    {
        var draft = KanbanCardTransfer.FromTextCard("  Fix login bug  \r\nSecond line\r\nThird");
        Assert.Equal("Fix login bug", draft.Title);
        Assert.Equal("Second line\nThird", draft.Description);
        Assert.Empty(draft.DependencyIds);
        var singleLine = KanbanCardTransfer.FromTextCard("  Buy milk  ");
        Assert.Equal("Buy milk", singleLine.Title);
        Assert.Equal("", singleLine.Description);

        var board = KanbanTestData.Board();
        var result = new KanbanBoardService(board).CreateTask(draft, Guid.NewGuid(), KanbanTestData.Utc, out var id);
        Assert.True(result.Success, result.Message);
        var task = board.Tasks.Single(candidate => candidate.Id == id);
        Assert.Equal(KanbanTaskStatus.Backlog, task.Status);
        Assert.Equal("Fix login bug", task.Title);
        Assert.Equal(draft.Description, task.Description);
    }

    [Fact]
    public void BlankLongAndOversizedTextStaysWithinTaskLimits()
    {
        Assert.Equal(KanbanCardTransfer.UntitledTaskTitle, KanbanCardTransfer.FromTextCard("   \n\t ").Title);
        Assert.Equal("", KanbanCardTransfer.FromTextCard("").Description);
        var longTitle = KanbanCardTransfer.FromTextCard(new string('x', 500) + "\nbody");
        Assert.Equal(KanbanRules.MaximumTitleLength, longTitle.Title.Length);
        var longBody = KanbanCardTransfer.FromTextCard("Heading\n" + new string('a', KanbanRules.MaximumDescriptionLength + 500));
        Assert.Equal("Heading", longBody.Title);
        Assert.Equal(KanbanRules.MaximumDescriptionLength, longBody.Description.Length);
    }

    [Fact]
    public void TaskBecomesTextCardTextAndStaysWithinCanvasLimit()
    {
        Assert.Equal("Title\nDetails", KanbanCardTransfer.ToTextCardText(TaskView("Title", "Details")));
        Assert.Equal("Title", KanbanCardTransfer.ToTextCardText(TaskView("Title", "   ")));
        Assert.Equal("Title", KanbanCardTransfer.ToTextCardText(TaskView("Title", "Title")));
        var longTask = TaskView("Title", new string('d', 20000));
        Assert.Equal(KanbanCardTransfer.MaximumTextCardLength, KanbanCardTransfer.ToTextCardText(longTask).Length);
        Assert.Equal(AnnotationDocument.MaximumTextLength, KanbanCardTransfer.MaximumTextCardLength);
    }

    [Fact]
    public void RoundTripKeepsTaskTitleAndDescription()
    {
        var original = TaskView("Ship board", "Line one\nLine two");
        var draft = KanbanCardTransfer.FromTextCard(KanbanCardTransfer.ToTextCardText(original));
        Assert.Equal(original.Title, draft.Title);
        Assert.Equal(original.Description, draft.Description);
    }

    [Fact]
    public void BoardKeepsASmallDefaultSizeInsteadOfStretchingOverTheProjectArea()
    {
        Assert.True(KanbanInlineLayout.TryLayout(2400, 1400, null, null, out var layout));
        Assert.Equal(KanbanInlineLayout.DefaultBoardWidth, layout.Area.Width);
        Assert.Equal(KanbanInlineLayout.DefaultBoardHeight, layout.Area.Height);
        Assert.Equal(KanbanInlineLayout.Padding, layout.Area.X);
        Assert.Equal(KanbanInlineLayout.BoardTop, layout.Area.Y);
        Assert.True(layout.Area.Width < 2400 - KanbanInlineLayout.Padding * 2);
        Assert.True(layout.Area.Height < 1400 - KanbanInlineLayout.Padding * 2);
    }

    [Fact]
    public void ResizedBoardUsesThePreferredSizeAndStaysInsideTheZone()
    {
        Assert.True(KanbanInlineLayout.TryLayout(2400, 1400, new KanbanInlineSize(900, 420), null, out var resized));
        Assert.Equal(900, resized.Area.Width);
        Assert.Equal(420, resized.Area.Height);

        Assert.True(KanbanInlineLayout.TryLayout(2400, 1400, new KanbanInlineSize(10, 10), null, out var small));
        Assert.Equal(KanbanInlineLayout.MinimumBoardWidth, small.Area.Width);
        Assert.Equal(KanbanInlineLayout.MinimumBoardHeight, small.Area.Height);

        Assert.True(KanbanInlineLayout.TryLayout(KanbanInlineLayout.MinimumZoneWidth,
            KanbanInlineLayout.MinimumZoneHeight, new KanbanInlineSize(5000, 5000), null, out var clamped));
        Assert.Equal(KanbanInlineLayout.MinimumZoneWidth - KanbanInlineLayout.Padding * 2, clamped.Area.Width);
        Assert.Equal(KanbanInlineLayout.MinimumZoneHeight - KanbanInlineLayout.BoardTop - KanbanInlineLayout.Padding, clamped.Area.Height);
        Assert.True(clamped.Area.X + clamped.Area.Width <= KanbanInlineLayout.MinimumZoneWidth - KanbanInlineLayout.Padding + 0.001);
        Assert.True(clamped.Area.Y + clamped.Area.Height <= KanbanInlineLayout.MinimumZoneHeight - KanbanInlineLayout.Padding + 0.001);
    }

    [Fact]
    public void ResizeHandleSitsInTheBottomRightCornerOfTheBoard()
    {
        Assert.True(KanbanInlineLayout.TryLayout(1600, 900, null, null, out var layout));
        var handle = layout.ResizeHandle;
        Assert.Equal(KanbanInlineLayout.ResizeHandleSize, handle.Width);
        Assert.Equal(KanbanInlineLayout.ResizeHandleSize, handle.Height);
        Assert.Equal(layout.Area.X + layout.Area.Width - KanbanInlineLayout.ResizeHandleSize, handle.X);
        Assert.Equal(layout.Area.Y + layout.Area.Height - KanbanInlineLayout.ResizeHandleSize, handle.Y);
        Assert.True(layout.HitResizeHandle(handle.X + 1, handle.Y + 1));
        Assert.False(layout.HitResizeHandle(layout.Area.X, layout.Area.Y));
        Assert.Null(layout.FindTask(handle.X + 1, handle.Y + 1));
    }

    [Theory]
    [InlineData(47.9, 47.9, KanbanInlineLod.Hidden)]
    [InlineData(48, 48, KanbanInlineLod.Placeholder)]
    [InlineData(259.9, 200, KanbanInlineLod.Placeholder)]
    [InlineData(260, 140, KanbanInlineLod.Detailed)]
    [InlineData(400, 139.9, KanbanInlineLod.Placeholder)]
    [InlineData(600, 400, KanbanInlineLod.Detailed)]
    [InlineData(double.NaN, 200, KanbanInlineLod.Hidden)]
    public void ZoomLodChoosesDetailPlaceholderOrHidden(double width, double height, KanbanInlineLod expected)
        => Assert.Equal(expected, KanbanInlineLayout.GetLod(width, height));

    [Fact]
    public void ToggleSitsTopLeftAndPlaceholderStaysBelowIt()
    {
        var toggle = KanbanInlineLayout.ToggleRect(1000, 600);
        Assert.Equal(new KanbanRect(KanbanInlineLayout.Padding, KanbanInlineLayout.Padding,
            KanbanInlineLayout.ToggleWidth, KanbanInlineLayout.ToggleHeight), toggle);
        var placeholder = KanbanInlineLayout.PlaceholderRect(1000, 600);
        Assert.Equal(KanbanInlineLayout.Padding, placeholder.X);
        Assert.Equal(KanbanInlineLayout.BoardTop, placeholder.Y);
        Assert.True(toggle.Y + toggle.Height <= placeholder.Y);
        var tiny = KanbanInlineLayout.ToggleRect(20, 12);
        Assert.True(tiny.Width >= 1 && tiny.Height >= 1);
        Assert.True(tiny.X + tiny.Width <= 20);
        Assert.True(tiny.Y + tiny.Height <= 12);
    }

    private static KanbanTaskView TaskView(string title, string description) => new(
        Guid.NewGuid(), title, description, KanbanTaskStatus.Backlog,
        Array.Empty<Guid>(), Array.Empty<Guid>(), KanbanTestData.Utc, KanbanTestData.Utc);
}
