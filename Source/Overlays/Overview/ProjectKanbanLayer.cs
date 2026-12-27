using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.Kanban;
using CanvasDesktop.Workspace;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Paints the inline Kanban toggle and board inside regular project areas.
/// The toggle is off by default. Zooming out swaps details for a cached placeholder,
/// then hides the toggle and board when the area becomes very small.
/// The board is passive: input lives in <see cref="KanbanBoardDragTool"/> and
/// <see cref="OverviewManager"/>. Layout and hit testing share <see cref="KanbanInlineLayout"/>.
/// </summary>
internal sealed class ProjectKanbanLayer(
    Func<Guid, KanbanBoardView?> boardOf,
    Func<Guid, KanbanInlineSize?> sizeOf,
    Func<long> revision,
    Func<KanbanInlineDragPreview?>? dragPreview = null,
    Func<KanbanDropTarget?>? dropPreview = null) : IOverviewAnnotationLayer
{
    private static readonly Pen DropAllowed = FrozenPen(Color.FromRgb(52, 211, 153), 2.5);
    private static readonly Pen DropBlocked = FrozenPen(Color.FromRgb(251, 113, 133), 2.5);
    private static readonly Brush BoardFill = Frozen(Color.FromArgb(242, 22, 33, 51));
    private static readonly Pen BoardBorder = FrozenPen(Color.FromRgb(59, 78, 104), 1.2);
    private static readonly Pen GripPen = FrozenPen(Color.FromRgb(127, 147, 173), 1.4);
    private static readonly Brush ColumnFill = Frozen(Color.FromRgb(23, 34, 52));
    private static readonly Pen ColumnBorder = FrozenPen(Color.FromRgb(48, 65, 88), 1);
    private static readonly Brush CardFill = Frozen(Color.FromRgb(32, 45, 66));
    private static readonly Pen CardBorder = FrozenPen(Color.FromRgb(51, 71, 99), 1);
    private static readonly Brush HeaderText = Frozen(Color.FromRgb(199, 210, 227));
    private static readonly Brush CardText = Frozen(Color.FromRgb(241, 245, 249));
    private static readonly Brush MutedText = Frozen(Color.FromRgb(143, 159, 181));
    private static readonly Brush OverflowText = Frozen(Color.FromRgb(147, 197, 253));
    private static readonly Brush ToggleFill = Frozen(Color.FromArgb(235, 17, 26, 43));
    private static readonly Pen ToggleBorder = FrozenPen(Color.FromRgb(71, 92, 120), 1);
    private static readonly Brush ToggleOnFill = Frozen(Color.FromArgb(245, 30, 64, 105));
    private static readonly Pen ToggleOnBorder = FrozenPen(Color.FromRgb(96, 165, 250), 1.4);
    private static readonly Brush ToggleGlyphOff = Frozen(Color.FromRgb(112, 132, 159));
    private static readonly Brush ToggleGlyphOn = Frozen(Color.FromRgb(191, 219, 254));
    private static readonly FontFamily Family = new("Segoe UI");
    private static readonly Typeface SemiBold = new(Family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Regular = new(Family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private sealed record LayoutEntry(double ZoneWidth, double ZoneHeight, KanbanInlineSize? Preferred, KanbanInlineBoard Layout);
    private sealed record ArtworkEntry(double ZoneWidth, double ZoneHeight, double PixelsPerDip,
        KanbanInlineLod Lod, bool Visible, DrawingGroup Artwork);

    private long _knownRevision = -1;
    private readonly Dictionary<Guid, KanbanBoardView?> _boards = new();
    private readonly Dictionary<Guid, LayoutEntry> _layouts = new();
    private readonly Dictionary<Guid, ArtworkEntry> _artwork = new();

    internal void Invalidate()
    {
        _knownRevision = -1;
        _boards.Clear();
        _layouts.Clear();
        _artwork.Clear();
    }

    public void Draw(DrawingContext dc, OverviewAnnotationContext context)
    {
        if (OverviewZoomDefaults.IsTitleOnlyZoom(context.View.Zoom)) return;
        long current = revision();
        if (current != _knownRevision) Invalidate();
        _knownRevision = current;
        double scaleX = context.View.Zoom / context.Dpi.DpiScaleX;
        double scaleY = context.View.Zoom / context.Dpi.DpiScaleY;
        if (scaleX <= 0 || scaleY <= 0) return;
        var viewport = new Rect(-32, -32, context.Size.Width + 64, context.Size.Height + 64);
        var target = dropPreview?.Invoke();
        foreach (var zone in context.Frame.Zones)
        {
            if (zone.IsMission || zone.IsTemporaryArea) continue;
            var rect = context.Project(zone.Bounds);
            if (!viewport.IntersectsWith(rect)) continue;
            // The projected rect is in DIPs, so both painting and input use one LOD rule.
            var lod = KanbanInlineLayout.GetLod(rect.Width, rect.Height);
            if (lod == KanbanInlineLod.Hidden) continue;
            bool visible = zone.KanbanVisible;
            KanbanInlineBoard? layout = null;
            if (lod == KanbanInlineLod.Detailed && visible && TryLayout(zone, out var boardLayout))
                layout = boardLayout;
            var artwork = ArtworkFor(zone, lod, visible, layout, context.Dpi.PixelsPerDip);
            dc.PushTransform(new TranslateTransform(rect.X, rect.Y));
            dc.PushTransform(new ScaleTransform(scaleX, scaleY));
            dc.DrawDrawing(artwork);
            if (layout != null && target?.ProjectId == zone.Id)
            {
                var bounds = target.Column?.Rect ?? layout.Area;
                var pen = target.Error == null ? DropAllowed : DropBlocked;
                dc.DrawRoundedRectangle(null, pen, new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height), 5, 5);
                if (target.LineY is { } y && target.Column is { } column)
                {
                    var header = column.HeaderRect;
                    dc.DrawLine(DropAllowed, new Point(header.X, y), new Point(header.X + header.Width, y));
                }
            }
            dc.Pop();
            dc.Pop();
            if (layout != null && target?.ProjectId == zone.Id && target.Error is { } error)
            {
                var area = layout.Area;
                var projected = new Rect(rect.X + area.X * scaleX, rect.Y + area.Y * scaleY,
                    area.Width * scaleX, area.Height * scaleY);
                DrawDropError(dc, context, projected, error);
            }
        }
        if (dragPreview?.Invoke() is { } drag) DrawDragPreview(dc, context, drag);
    }

    private KanbanBoardView? BoardOf(Guid projectId)
    {
        if (!_boards.TryGetValue(projectId, out var board))
        {
            board = boardOf(projectId);
            _boards[projectId] = board;
        }
        return board;
    }

    private bool TryLayout(ZoneView zone, out KanbanInlineBoard layout)
    {
        layout = null!;
        var preferred = sizeOf(zone.Id);
        if (_layouts.TryGetValue(zone.Id, out var cached) && cached.ZoneWidth == zone.Bounds.W
            && cached.ZoneHeight == zone.Bounds.H && cached.Preferred == preferred)
        {
            layout = cached.Layout;
            return true;
        }
        if (!KanbanInlineLayout.TryLayout(zone.Bounds.W, zone.Bounds.H, preferred, BoardOf(zone.Id), out layout))
        {
            _layouts.Remove(zone.Id);
            return false;
        }
        _layouts[zone.Id] = new(zone.Bounds.W, zone.Bounds.H, preferred, layout);
        return true;
    }

    private DrawingGroup ArtworkFor(ZoneView zone, KanbanInlineLod lod, bool visible,
        KanbanInlineBoard? layout, double pixelsPerDip)
    {
        if (_artwork.TryGetValue(zone.Id, out var cached) && cached.ZoneWidth == zone.Bounds.W
            && cached.ZoneHeight == zone.Bounds.H && cached.PixelsPerDip == pixelsPerDip
            && cached.Lod == lod && cached.Visible == visible) return cached.Artwork;
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            if (lod == KanbanInlineLod.Placeholder)
                PaintPlaceholder(dc, zone.Bounds.W, zone.Bounds.H, visible);
            else
            {
                PaintToggle(dc, zone.Bounds.W, zone.Bounds.H, visible, pixelsPerDip);
                if (visible && layout is { } boardLayout) PaintBoard(dc, boardLayout, pixelsPerDip);
            }
        }
        drawing.Freeze();
        _artwork[zone.Id] = new(zone.Bounds.W, zone.Bounds.H, pixelsPerDip, lod, visible, drawing);
        return drawing;
    }

    private static void DrawDropError(DrawingContext dc, OverviewAnnotationContext context, Rect board, string error)
    {
        if (!board.IntersectsWith(new Rect(context.Size))) return;
        var label = new FormattedText(error, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            SemiBold, 12, CardText, context.Dpi.PixelsPerDip) { MaxTextWidth = Math.Max(1, context.Size.Width - 32) };
        double width = label.Width + 20, height = label.Height + 12;
        double x = Math.Clamp(board.Left, 4, Math.Max(4, context.Size.Width - width - 4));
        double y = board.Bottom + height + 12 <= context.Size.Height ? board.Bottom + 6 : Math.Max(4, board.Top - height - 6);
        dc.DrawRoundedRectangle(BoardFill, DropBlocked, new Rect(x, y, width, height), 5, 5);
        dc.DrawText(label, new Point(x + 10, y + 6));
    }

    private static void PaintToggle(DrawingContext dc, double zoneWidth, double zoneHeight, bool on,
        double pixelsPerDip)
    {
        var toggle = KanbanInlineLayout.ToggleRect(zoneWidth, zoneHeight);
        var bounds = new Rect(toggle.X, toggle.Y, toggle.Width, toggle.Height);
        dc.DrawRoundedRectangle(on ? ToggleOnFill : ToggleFill, on ? ToggleOnBorder : ToggleBorder, bounds, 5, 5);
        var glyph = on ? ToggleGlyphOn : ToggleGlyphOff;
        double glyphX = bounds.X + 8, glyphY = bounds.Y + Math.Max(1, (bounds.Height - 10) / 2);
        for (int column = 0; column < 3; column++)
            dc.DrawRoundedRectangle(glyph, null, new Rect(glyphX + column * 4, glyphY, 2.4, 10), 1, 1);
        DrawText(dc, "Kanban", 9.5, on ? CardText : MutedText, SemiBold, pixelsPerDip,
            bounds.X + 23, bounds.Y + 4, bounds.Width - 28, singleLine: true);
    }

    private static void PaintPlaceholder(DrawingContext dc, double zoneWidth, double zoneHeight, bool visible)
    {
        var toggle = KanbanInlineLayout.ToggleRect(zoneWidth, zoneHeight);
        dc.DrawRoundedRectangle(visible ? ToggleOnFill : ToggleFill, visible ? ToggleOnBorder : ToggleBorder,
            new Rect(toggle.X, toggle.Y, toggle.Width, toggle.Height), 5, 5);
        if (!visible) return;
        var area = KanbanInlineLayout.PlaceholderRect(zoneWidth, zoneHeight);
        var rect = new Rect(area.X, area.Y, area.Width, area.Height);
        dc.DrawRoundedRectangle(BoardFill, BoardBorder, rect, 7, 7);
        for (int index = 1; index < 3; index++)
        {
            double x = rect.X + rect.Width * index / 3;
            dc.DrawLine(ColumnBorder, new Point(x, rect.Y + 8), new Point(x, rect.Y + Math.Max(8, rect.Height - 8)));
        }
    }

    private static void PaintBoard(DrawingContext dc, KanbanInlineBoard layout, double pixelsPerDip)
    {
        dc.DrawRoundedRectangle(BoardFill, BoardBorder,
            new Rect(layout.Area.X, layout.Area.Y, layout.Area.Width, layout.Area.Height), 7, 7);
        foreach (var column in layout.Columns)
        {
            dc.DrawRoundedRectangle(ColumnFill, ColumnBorder,
                new Rect(column.Rect.X, column.Rect.Y, column.Rect.Width, column.Rect.Height), 5, 5);
            dc.PushClip(new RectangleGeometry(new Rect(column.Rect.X, column.Rect.Y,
                column.Rect.Width, column.Rect.Height)));
            string heading = $"{column.Status} · {column.Cards.Count + column.HiddenTaskCount}";
            double headingWidth = column.HeaderRect.Width;
            if (column.AddButton is { } add)
            {
                headingWidth -= add.Width;
                dc.DrawRoundedRectangle(CardFill, CardBorder, new Rect(add.X, add.Y + 2, add.Width, add.Height - 4), 4, 4);
                DrawText(dc, "+", 13, OverflowText, SemiBold, pixelsPerDip, add.X + 3, add.Y + 1, add.Width, singleLine: true);
                if (headingWidth < 55) heading = column.Status.ToString();
            }
            DrawText(dc, heading, headingWidth < 45 ? 8 : 9, HeaderText, SemiBold, pixelsPerDip,
                column.HeaderRect.X, column.HeaderRect.Y + 4, headingWidth, singleLine: true);
            double bodyTop = column.HeaderRect.Y + KanbanInlineLayout.HeaderHeight + KanbanInlineLayout.HeaderGap;
            if (column.Cards.Count == 0 && column.HiddenTaskCount == 0)
            {
                DrawText(dc, column.Status == KanbanTaskStatus.Running ? "Reserved for execution" : "No tasks",
                    8.2, MutedText, Regular, pixelsPerDip, column.Rect.X + KanbanInlineLayout.ColumnPadding,
                    bodyTop + 2, column.Rect.Width - KanbanInlineLayout.ColumnPadding * 2, singleLine: false, maxLines: 2);
            }
            foreach (var card in column.Cards)
                PaintCard(dc, card, pixelsPerDip);
            if (column.OverflowButton is { } more)
                DrawText(dc, $"+{column.HiddenTaskCount} more ›", 9, OverflowText, SemiBold, pixelsPerDip,
                    more.X, more.Y, more.Width, singleLine: true);
            dc.Pop();
        }
        PaintResizeHandle(dc, layout.ResizeHandle);
    }

    private static void PaintResizeHandle(DrawingContext dc, KanbanRect handle)
    {
        double right = handle.X + handle.Width - 3;
        double bottom = handle.Y + handle.Height - 3;
        for (int step = 1; step <= 3; step++)
        {
            double length = step * 4.0;
            dc.DrawLine(GripPen, new Point(right - length, bottom), new Point(right, bottom - length));
        }
    }

    private static void PaintCard(DrawingContext dc, KanbanInlineCard card, double pixelsPerDip)
    {
        var rect = new Rect(card.Rect.X, card.Rect.Y, card.Rect.Width, card.Rect.Height);
        dc.DrawRoundedRectangle(CardFill, CardBorder, rect, 4, 4);
        var accent = StatusBrush(card.Status);
        dc.DrawRoundedRectangle(accent, null, new Rect(rect.X + 1.5, rect.Y + 5, 2.2, rect.Height - 10), 1, 1);
        DrawText(dc, card.Title, 8.8, CardText, SemiBold, pixelsPerDip,
            rect.X + 8, rect.Y + 7, rect.Width - 13, singleLine: true);
    }

    private static void DrawText(DrawingContext dc, string value, double size, Brush brush, Typeface typeface,
        double pixelsPerDip, double x, double y, double maxWidth, bool singleLine, int maxLines = 0)
    {
        if (string.IsNullOrEmpty(value) || maxWidth <= 1) return;
        var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, size, brush, pixelsPerDip)
        {
            MaxTextWidth = maxWidth,
            Trimming = TextTrimming.CharacterEllipsis
        };
        if (singleLine || maxLines == 1) text.MaxLineCount = 1;
        else if (maxLines > 1) text.MaxLineCount = maxLines;
        dc.DrawText(text, new Point(x, y));
    }

    private static void DrawDragPreview(DrawingContext dc, OverviewAnnotationContext context, KanbanInlineDragPreview drag)
    {
        var projected = context.View.WorldToDip(new CanvasRect(drag.World.X, drag.World.Y, 0, 0));
        const double width = 190, height = 34;
        double x = Math.Clamp(projected.X + 14, 4, Math.Max(4, context.Size.Width - width - 4));
        double y = Math.Clamp(projected.Y + 14, 4, Math.Max(4, context.Size.Height - height - 4));
        var rect = new Rect(x, y, width, height);
        var fill = Frozen(Color.FromArgb(235, 32, 45, 66));
        var border = new Pen(Frozen(Color.FromRgb(96, 165, 250)), 1.5);
        dc.DrawRoundedRectangle(fill, border, rect, 6, 6);
        var text = new FormattedText(drag.Title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            SemiBold, 11, Brushes.White, context.Dpi.PixelsPerDip)
        {
            MaxTextWidth = width - 16,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
        dc.DrawText(text, new Point(x + 8, y + (height - text.Height) / 2));
    }

    private static Brush StatusBrush(KanbanTaskStatus status) => status switch
    {
        KanbanTaskStatus.Backlog => Frozen(Color.FromRgb(100, 116, 139)),
        KanbanTaskStatus.Ready => Frozen(Color.FromRgb(96, 165, 250)),
        KanbanTaskStatus.Running => Frozen(Color.FromRgb(147, 197, 253)),
        KanbanTaskStatus.Review => Frozen(Color.FromRgb(251, 191, 36)),
        KanbanTaskStatus.Done => Frozen(Color.FromRgb(52, 211, 153)),
        KanbanTaskStatus.Blocked => Frozen(Color.FromRgb(251, 113, 133)),
        KanbanTaskStatus.Archived => Frozen(Color.FromRgb(148, 163, 184)),
        _ => Brushes.SlateGray
    };

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color, double thickness)
    {
        var pen = new Pen(Frozen(color), thickness);
        pen.Freeze();
        return pen;
    }
}
