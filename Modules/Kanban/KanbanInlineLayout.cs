namespace CanvasDesktop.Kanban;

/// <summary>A rectangle in zone-local canvas units (origin at the zone's top-left corner).</summary>
public readonly record struct KanbanRect(double X, double Y, double Width, double Height)
{
    public bool Contains(double x, double y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}

/// <summary>A preferred inline board size in canvas units.</summary>
public readonly record struct KanbanInlineSize(double Width, double Height);

public readonly record struct KanbanInlineCard(Guid TaskId, string Title, KanbanTaskStatus Status, KanbanRect Rect);

public enum KanbanInlineLod { Hidden, Placeholder, Detailed }

public sealed record KanbanInlineColumn(
    KanbanTaskStatus Status,
    KanbanRect Rect,
    KanbanRect HeaderRect,
    IReadOnlyList<KanbanInlineCard> Cards,
    int HiddenTaskCount)
{
    // The line tracks the painted gap, but the destination list will no longer contain the dragged card.
    public (int Index, double LineY) InsertionAt(double localY, Guid? sourceId)
    {
        int index = 0;
        foreach (var card in Cards)
        {
            if (localY < card.Rect.Y + card.Rect.Height / 2)
                return (index, card.Rect.Y - KanbanInlineLayout.CardGap / 2);
            if (card.TaskId != sourceId) index++;
        }
        // Insert before any hidden cards so the last visible gap is meaningful on compact boards.
        return (index, KanbanInlineLayout.OverflowY(this) - KanbanInlineLayout.CardGap / 2);
    }

    public KanbanRect? AddButton => Status == KanbanTaskStatus.Running ? null
        : new(HeaderRect.X + HeaderRect.Width - 18, HeaderRect.Y, 18, HeaderRect.Height);

    public KanbanRect? OverflowButton => HiddenTaskCount == 0 ? null
        : new(HeaderRect.X, KanbanInlineLayout.OverflowY(this), HeaderRect.Width, KanbanInlineLayout.OverflowHeight);
}

/// <summary>Detached layout for the board drawn inside a project area, shared by paint and hit testing.</summary>
public sealed record KanbanInlineBoard(
    KanbanRect Area,
    IReadOnlyList<KanbanInlineColumn> Columns,
    KanbanRect ResizeHandle)
{
    public KanbanInlineColumn? FindColumn(double localX, double localY)
        => !Area.Contains(localX, localY) || HitResizeHandle(localX, localY) ? null
            : Columns.FirstOrDefault(column => column.Rect.Contains(localX, localY));

    public KanbanInlineCard? FindTask(double localX, double localY)
    {
        foreach (var column in Columns)
            foreach (var card in column.Cards)
                if (card.Rect.Contains(localX, localY))
                    return card;
        return null;
    }

    public bool HitResizeHandle(double localX, double localY)
        => ResizeHandle.Contains(localX, localY);
}

/// <summary>
/// Deterministic inline board layout. A regular project area shows its board as soon as it is
/// at least <see cref="MinimumZoneWidth"/> wide and <see cref="MinimumZoneHeight"/> high.
/// The board itself keeps a small size that the user can resize within the area.
/// </summary>
public static class KanbanInlineLayout
{
    public const double MinimumZoneWidth = 840;
    public const double MinimumZoneHeight = 480;
    public const double DefaultBoardWidth = 720;
    public const double DefaultBoardHeight = 320;
    public const double MinimumBoardWidth = 520;
    public const double MinimumBoardHeight = 220;
    public const double ResizeHandleSize = 18;
    public const double Padding = 14;
    public const double ToggleWidth = 88;
    public const double ToggleHeight = 24;
    public const double ToggleGap = 8;
    public const double BoardTop = Padding + ToggleHeight + ToggleGap;
    public const double HiddenMaxProjectedSize = 48;
    public const double DetailMinProjectedWidth = 260;
    public const double DetailMinProjectedHeight = 140;
    public const double ColumnGap = 8;
    public const double ColumnPadding = 7;
    public const double HeaderHeight = 22;
    public const double HeaderGap = 4;
    public const double CardHeight = 30;
    public const double CardGap = 6;
    public const double OverflowHeight = 18;

    private static readonly IReadOnlyList<KanbanTaskStatus> StandardColumns =
    [
        KanbanTaskStatus.Backlog,
        KanbanTaskStatus.Ready,
        KanbanTaskStatus.Running,
        KanbanTaskStatus.Review,
        KanbanTaskStatus.Done,
        KanbanTaskStatus.Blocked
    ];

    private static readonly IReadOnlyList<KanbanTaskStatus> StandardColumnsWithArchived =
    [
        KanbanTaskStatus.Backlog,
        KanbanTaskStatus.Ready,
        KanbanTaskStatus.Running,
        KanbanTaskStatus.Review,
        KanbanTaskStatus.Done,
        KanbanTaskStatus.Blocked,
        KanbanTaskStatus.Archived
    ];

    /// <summary>True when the area is large enough to show its board.</summary>
    public static bool ZoneFits(double zoneWidth, double zoneHeight)
        => double.IsFinite(zoneWidth) && double.IsFinite(zoneHeight)
            && zoneWidth >= MinimumZoneWidth && zoneHeight >= MinimumZoneHeight;

    /// <summary>Chooses full detail, a cheap placeholder or nothing from the projected area size in DIPs.</summary>
    public static KanbanInlineLod GetLod(double projectedWidth, double projectedHeight)
    {
        if (!double.IsFinite(projectedWidth) || !double.IsFinite(projectedHeight)
            || projectedWidth <= 0 || projectedHeight <= 0) return KanbanInlineLod.Hidden;
        if (Math.Max(projectedWidth, projectedHeight) < HiddenMaxProjectedSize) return KanbanInlineLod.Hidden;
        return projectedWidth >= DetailMinProjectedWidth && projectedHeight >= DetailMinProjectedHeight
            ? KanbanInlineLod.Detailed : KanbanInlineLod.Placeholder;
    }

    /// <summary>The toggle button in the top-left corner inside a project area.</summary>
    public static KanbanRect ToggleRect(double zoneWidth, double zoneHeight)
    {
        double width = Math.Min(ToggleWidth, Math.Max(1, zoneWidth - Padding * 2));
        double height = Math.Min(ToggleHeight, Math.Max(1, zoneHeight - Padding * 2));
        return new(Math.Clamp(Padding, 0, Math.Max(0, zoneWidth - width)),
            Math.Clamp(Padding, 0, Math.Max(0, zoneHeight - height)), width, height);
    }

    /// <summary>The board placeholder rectangle below the toggle, clamped to the area.</summary>
    public static KanbanRect PlaceholderRect(double zoneWidth, double zoneHeight) => new(
        Padding, BoardTop,
        Math.Min(DefaultBoardWidth, Math.Max(1, zoneWidth - Padding * 2)),
        Math.Min(DefaultBoardHeight, Math.Max(1, zoneHeight - BoardTop - Padding)));

    /// <summary>Keeps a requested board size inside the allowed range.</summary>
    public static KanbanInlineSize ClampPreferredSize(double width, double height)
    {
        double safeWidth = double.IsFinite(width) ? width : DefaultBoardWidth;
        double safeHeight = double.IsFinite(height) ? height : DefaultBoardHeight;
        return new(Math.Max(MinimumBoardWidth, safeWidth), Math.Max(MinimumBoardHeight, safeHeight));
    }

    /// <summary>Resolves the board size: the preferred size, or the default, clamped to the area inside the zone.</summary>
    public static KanbanInlineSize ResolveSize(double zoneWidth, double zoneHeight, KanbanInlineSize? preferred)
    {
        double availableWidth = Math.Max(1, zoneWidth - Padding * 2);
        double availableHeight = Math.Max(1, zoneHeight - BoardTop - Padding);
        var wanted = preferred ?? new KanbanInlineSize(DefaultBoardWidth, DefaultBoardHeight);
        double width = double.IsFinite(wanted.Width) ? wanted.Width : DefaultBoardWidth;
        double height = double.IsFinite(wanted.Height) ? wanted.Height : DefaultBoardHeight;
        return new(
            Math.Clamp(width, Math.Min(MinimumBoardWidth, availableWidth), availableWidth),
            Math.Clamp(height, Math.Min(MinimumBoardHeight, availableHeight), availableHeight));
    }

    public static bool TryLayout(double zoneWidth, double zoneHeight, KanbanInlineSize? preferred,
        KanbanBoardView? board, out KanbanInlineBoard layout)
    {
        layout = null!;
        if (!ZoneFits(zoneWidth, zoneHeight)) return false;
        var tasks = board?.Tasks ?? Array.Empty<KanbanTaskView>();
        var statuses = tasks.Any(task => task.Status == KanbanTaskStatus.Archived)
            ? StandardColumnsWithArchived : StandardColumns;

        var size = ResolveSize(zoneWidth, zoneHeight, preferred);
        double areaX = Padding, areaY = BoardTop;
        double areaWidth = size.Width;
        double areaHeight = size.Height;
        double columnWidth = (areaWidth - ColumnGap * (statuses.Count - 1)) / statuses.Count;
        double bodyHeight = areaHeight - ColumnPadding * 2 - HeaderHeight - HeaderGap;

        var columns = new List<KanbanInlineColumn>(statuses.Count);
        for (int index = 0; index < statuses.Count; index++)
        {
            var status = statuses[index];
            double columnX = areaX + index * (columnWidth + ColumnGap);
            var columnRect = new KanbanRect(columnX, areaY, columnWidth, areaHeight);
            var headerRect = new KanbanRect(columnX + ColumnPadding, areaY + ColumnPadding,
                Math.Max(1, columnWidth - ColumnPadding * 2), HeaderHeight);
            double bodyTop = headerRect.Y + HeaderHeight + HeaderGap;
            double bodyBottom = areaY + areaHeight - ColumnPadding;

            var columnTasks = tasks.Where(task => task.Status == status).ToArray();
            int capacity = Math.Max(0, (int)Math.Floor((bodyBottom - bodyTop + CardGap) / (CardHeight + CardGap)));
            bool overflow = columnTasks.Length > capacity;
            int visibleCount = overflow ? Math.Max(0, capacity - 1) : Math.Min(capacity, columnTasks.Length);

            var cards = new List<KanbanInlineCard>(visibleCount);
            for (int cardIndex = 0; cardIndex < visibleCount; cardIndex++)
            {
                var task = columnTasks[cardIndex];
                double cardY = bodyTop + cardIndex * (CardHeight + CardGap);
                cards.Add(new KanbanInlineCard(task.Id, task.Title, task.Status,
                    new KanbanRect(columnX + ColumnPadding, cardY,
                        Math.Max(1, columnWidth - ColumnPadding * 2), CardHeight)));
            }
            columns.Add(new KanbanInlineColumn(status, columnRect, headerRect, cards,
                columnTasks.Length - visibleCount));
        }

        var handle = new KanbanRect(
            areaX + areaWidth - ResizeHandleSize,
            areaY + areaHeight - ResizeHandleSize,
            ResizeHandleSize, ResizeHandleSize);
        layout = new KanbanInlineBoard(new KanbanRect(areaX, areaY, areaWidth, areaHeight), columns, handle);
        return true;
    }

    /// <summary>Vertical position of the "+N more" label below the visible cards of a column.</summary>
    public static double OverflowY(KanbanInlineColumn column)
        => column.Cards.Count == 0
            ? column.HeaderRect.Y + HeaderHeight + HeaderGap
            : column.Cards[^1].Rect.Y + CardHeight + CardGap;
}
