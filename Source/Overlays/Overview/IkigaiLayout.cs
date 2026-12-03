using System;
using System.Windows.Media;

namespace CanvasDesktop.Overlays;

[Flags]
internal enum IkigaiCircle
{
    None = 0,
    Love = 1,
    GoodAt = 2,
    Needs = 4,
    PaidFor = 8,
}

internal sealed record IkigaiClassification(
    IkigaiCircle Circles,
    string Title,
    string? Description,
    Color Accent);

/// <summary>
/// Pure world-space geometry, zoom fade curve, and 15-subset classification
/// for the zoomed-out Ikigai Venn diagram on the main desktop.
/// </summary>
internal static class IkigaiLayout
{
    public const double ActivationZoom = 0.01;
    public const double FullOpacityZoom = 0.007;
    public const double CircleOffset = 55_000.0;
    public const double CircleRadius = 92_000.0;

    private const double CircleRadiusSquared = CircleRadius * CircleRadius;

    public static readonly Color LoveColor = Color.FromRgb(250, 204, 21);     // #FACC15 Yellow
    public static readonly Color GoodAtColor = Color.FromRgb(132, 204, 22);   // #84CC16 Lime
    public static readonly Color NeedsColor = Color.FromRgb(251, 113, 133);   // #FB7185 Coral
    public static readonly Color PaidForColor = Color.FromRgb(34, 211, 238);  // #22D3EE Cyan
    public static readonly Color IkigaiColor = Color.FromRgb(253, 224, 71);   // #FDE047 Warm Gold

    public static double OpacityForZoom(double zoom)
    {
        if (zoom >= ActivationZoom) return 0.0;
        if (zoom <= FullOpacityZoom) return 1.0;
        double t = (ActivationZoom - zoom) / (ActivationZoom - FullOpacityZoom);
        return t * t * (3.0 - 2.0 * t);
    }

    public static (double X, double Y) CircleCenter(IkigaiCircle circle) => circle switch
    {
        IkigaiCircle.Love => (0.0, -CircleOffset),
        IkigaiCircle.GoodAt => (-CircleOffset, 0.0),
        IkigaiCircle.Needs => (CircleOffset, 0.0),
        IkigaiCircle.PaidFor => (0.0, CircleOffset),
        _ => (0.0, 0.0),
    };

    public static IkigaiCircle EvaluatePoint(double worldX, double worldY)
    {
        var result = IkigaiCircle.None;
        if (Contains(IkigaiCircle.Love, worldX, worldY)) result |= IkigaiCircle.Love;
        if (Contains(IkigaiCircle.GoodAt, worldX, worldY)) result |= IkigaiCircle.GoodAt;
        if (Contains(IkigaiCircle.Needs, worldX, worldY)) result |= IkigaiCircle.Needs;
        if (Contains(IkigaiCircle.PaidFor, worldX, worldY)) result |= IkigaiCircle.PaidFor;
        return result;
    }

    public static IkigaiClassification? EvaluateZone(WorldRect bounds)
        => Classify(EvaluatePoint(bounds.X + bounds.W * 0.5, bounds.Y + bounds.H * 0.5));

    public static IkigaiClassification? Classify(IkigaiCircle circles) => circles switch
    {
        IkigaiCircle.None => null,

        // 4 single circles
        IkigaiCircle.Love => new(circles, "What you LOVE", null, LoveColor),
        IkigaiCircle.GoodAt => new(circles, "What you are GOOD AT", null, GoodAtColor),
        IkigaiCircle.Needs => new(circles, "What the world NEEDS", null, NeedsColor),
        IkigaiCircle.PaidFor => new(circles, "What you can be PAID FOR", null, PaidForColor),

        // 4 adjacent pairs
        IkigaiCircle.Love | IkigaiCircle.GoodAt => new(circles, "PASSION", null, Color.FromRgb(191, 204, 22)),
        IkigaiCircle.Love | IkigaiCircle.Needs => new(circles, "MISSION", null, Color.FromRgb(251, 159, 77)),
        IkigaiCircle.GoodAt | IkigaiCircle.PaidFor => new(circles, "PROFESSION", null, Color.FromRgb(83, 208, 130)),
        IkigaiCircle.Needs | IkigaiCircle.PaidFor => new(circles, "VOCATION", null, Color.FromRgb(143, 162, 186)),

        // 2 opposite pairs
        IkigaiCircle.Love | IkigaiCircle.PaidFor => new(circles, "What you LOVE \u00b7 What you can be PAID FOR", null, Color.FromRgb(142, 208, 130)),
        IkigaiCircle.GoodAt | IkigaiCircle.Needs => new(circles, "What you are GOOD AT \u00b7 What the world NEEDS", null, Color.FromRgb(192, 159, 78)),

        // 4 three-circle intersections
        IkigaiCircle.Love | IkigaiCircle.GoodAt | IkigaiCircle.PaidFor =>
            new(circles, "Love \u00b7 Good at \u00b7 Paid for", "Satisfaction, but feeling of uselessness", Color.FromRgb(139, 206, 94)),
        IkigaiCircle.Love | IkigaiCircle.GoodAt | IkigaiCircle.Needs =>
            new(circles, "Love \u00b7 Good at \u00b7 Needs", "Delight and fullness, but no wealth", Color.FromRgb(211, 174, 59)),
        IkigaiCircle.Love | IkigaiCircle.Needs | IkigaiCircle.PaidFor =>
            new(circles, "Love \u00b7 Needs \u00b7 Paid for", "Excitement and complacency, but sense of uncertainty", Color.FromRgb(178, 176, 131)),
        IkigaiCircle.GoodAt | IkigaiCircle.Needs | IkigaiCircle.PaidFor =>
            new(circles, "Good at \u00b7 Needs \u00b7 Paid for", "Comfortable, but feeling of emptiness", Color.FromRgb(139, 176, 131)),

        // Center (all 4)
        IkigaiCircle.Love | IkigaiCircle.GoodAt | IkigaiCircle.Needs | IkigaiCircle.PaidFor =>
            new(circles, "Ikigai", null, IkigaiColor),

        _ => null,
    };

    private static bool Contains(IkigaiCircle circle, double x, double y)
    {
        var (cx, cy) = CircleCenter(circle);
        double dx = x - cx;
        double dy = y - cy;
        return dx * dx + dy * dy <= CircleRadiusSquared;
    }
}
