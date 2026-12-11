using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

/// <summary>
/// One DIP layout shared by the drawn corner handles and their hit targets. It follows the
/// handles that text cards show, so an agent card resizes in the way users already know.
/// </summary>
internal static class AgentCardResizeLayout
{
    /// <summary>Smallest handle on a card that is zoomed far out.</summary>
    public const double MinimumHandleSize = 5;
    /// <summary>Largest handle, used by a card at its normal size and above.</summary>
    public const double MaximumHandleSize = 14;
    /// <summary>Below this projected size the handles would overlap the card controls.</summary>
    public const double MinimumShownCardSize = 48;

    private static readonly SolidColorBrush Fill = CreateFill();
    private static readonly Pen ThinBorder = CreateBorder(1);
    private static readonly Pen ThickBorder = CreateBorder(2);

    public static IReadOnlyList<Point> Corners(Rect card) =>
    [
        new(card.Left, card.Top),
        new(card.Right, card.Top),
        new(card.Right, card.Bottom),
        new(card.Left, card.Bottom)
    ];

    /// <summary>
    /// Handle size for a projected card box. It follows the card, so a small card does not
    /// carry a handle that covers a large part of it.
    /// </summary>
    public static double HandleSizeFor(Rect card) => System.Math.Clamp(
        System.Math.Min(card.Width, card.Height) / 10, MinimumHandleSize, MaximumHandleSize);

    public static bool Shows(CanvasRect dipBounds) =>
        dipBounds.Width >= MinimumShownCardSize && dipBounds.Height >= MinimumShownCardSize;

    public static AgentCardResizeCorner? HitTest(CanvasRect dipBounds, CanvasPoint dipPoint)
    {
        if (!Shows(dipBounds)) return null;
        var card = new Rect(dipBounds.X, dipBounds.Y, dipBounds.Width, dipBounds.Height);
        var corners = Corners(card);
        var layout = new AgentCardLayout(card);
        var point = new Point(dipPoint.X, dipPoint.Y);
        // Card buttons sit close to the bottom corners. A click on a button must act on that
        // button, so it never starts a resize.
        if (layout.ConsoleToggleRect?.Contains(point) == true || layout.CloseRect?.Contains(point) == true
            || layout.PlayStopRect?.Contains(point) == true) return null;
        // A card with controls shows the plug gear badge at its top-left, so the badge and its
        // clicks stay free. The corner handle still draws, because the badge is inside the card.
        var gear = layout.PlugGearRect;
        // The target stays a little larger than the drawn handle, so it is easy to grab.
        double distance = System.Math.Max(8, HandleSizeFor(card));
        AgentCardResizeCorner? nearest = null;
        for (int i = 0; i < corners.Count; i++)
        {
            var corner = (AgentCardResizeCorner)i;
            if (corner == AgentCardResizeCorner.TopLeft && gear?.Contains(point) == true) continue;
            double dx = dipPoint.X - corners[i].X, dy = dipPoint.Y - corners[i].Y;
            double candidate = System.Math.Sqrt(dx * dx + dy * dy);
            if (candidate > distance) continue;
            nearest = corner;
            distance = candidate;
        }
        return nearest;
    }

    public static void Draw(DrawingContext dc, Rect card)
    {
        double size = HandleSizeFor(card);
        double half = size / 2;
        double radius = System.Math.Min(2, half);
        var pen = size >= 10 ? ThickBorder : ThinBorder;
        foreach (var corner in Corners(card))
            dc.DrawRoundedRectangle(Fill, pen, new Rect(corner.X - half, corner.Y - half, size, size), radius, radius);
    }

    private static SolidColorBrush CreateFill()
    {
        var brush = new SolidColorBrush(Colors.White);
        brush.Freeze();
        return brush;
    }

    private static Pen CreateBorder(double thickness)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromRgb(30, 144, 255)), thickness);
        pen.Freeze();
        return pen;
    }
}
