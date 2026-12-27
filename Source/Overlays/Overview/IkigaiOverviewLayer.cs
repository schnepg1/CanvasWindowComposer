using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Passive annotation layer rendering the 4-circle Ikigai Venn diagram, labels,
/// and 3-circle leader callouts when zoomed out below 1% on the main desktop.
/// </summary>
internal sealed class IkigaiOverviewLayer(Func<bool> visible) : IOverviewAnnotationLayer
{
    private sealed record CircleVisual(IkigaiCircle Circle, Brush Fill, Pen Stroke);

    private sealed record LabelAnchor(double WorldX, double WorldY, string Text, double FontSize, Brush TextBrush, Brush PillFill, Pen PillBorder, bool Bold = false);

    private sealed record CalloutAnchor(double AnchorX, double AnchorY, double LabelX, double LabelY, string Text, Brush DotBrush, Pen LeaderPen);

    private static readonly Brush PillBackground = Freeze(new SolidColorBrush(Color.FromArgb(205, 15, 23, 42)));
    private static readonly Brush CenterPillBackground = Freeze(new SolidColorBrush(Color.FromArgb(228, 23, 29, 41)));
    private static readonly Pen NeutralPillBorder = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(140, 148, 163, 184))), 1.0));
    private static readonly Pen CenterPillBorder = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(215, 253, 224, 71))), 1.5));
    private static readonly Brush MutedTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(226, 232, 240)));
    private static readonly Brush CenterTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(254, 249, 195)));

    private static readonly CircleVisual[] Circles =
    [
        CreateCircle(IkigaiCircle.Love, IkigaiLayout.LoveColor),
        CreateCircle(IkigaiCircle.GoodAt, IkigaiLayout.GoodAtColor),
        CreateCircle(IkigaiCircle.Needs, IkigaiLayout.NeedsColor),
        CreateCircle(IkigaiCircle.PaidFor, IkigaiLayout.PaidForColor),
    ];

    private static readonly LabelAnchor[] Labels =
    [
        // 4 outer circles
        CreateCircleLabel(0, -108_000, "What you LOVE", IkigaiLayout.LoveColor),
        CreateCircleLabel(-108_000, 0, "What you are GOOD AT", IkigaiLayout.GoodAtColor),
        CreateCircleLabel(108_000, 0, "What the world NEEDS", IkigaiLayout.NeedsColor),
        CreateCircleLabel(0, 108_000, "What you can be PAID FOR", IkigaiLayout.PaidForColor),

        // 4 adjacent 2-circle intersections
        new(-64_000, -64_000, "PASSION", 12, Brushes.White, PillBackground, NeutralPillBorder, Bold: true),
        new(64_000, -64_000, "MISSION", 12, Brushes.White, PillBackground, NeutralPillBorder, Bold: true),
        new(-64_000, 64_000, "PROFESSION", 12, Brushes.White, PillBackground, NeutralPillBorder, Bold: true),
        new(64_000, 64_000, "VOCATION", 12, Brushes.White, PillBackground, NeutralPillBorder, Bold: true),

        // Center
        new(0, 0, "Ikigai", 15, CenterTextBrush, CenterPillBackground, CenterPillBorder, Bold: true),
    ];

    private static readonly CalloutAnchor[] Callouts =
    [
        CreateCallout(0, -48_000, 118_000, -134_000, "Delight and fullness, but no wealth", Color.FromRgb(211, 174, 59)),
        CreateCallout(-48_000, 0, -152_000, -108_000, "Satisfaction, but feeling of uselessness", Color.FromRgb(139, 206, 94)),
        CreateCallout(48_000, 0, 152_000, 108_000, "Excitement and complacency, but sense of uncertainty", Color.FromRgb(178, 176, 131)),
        CreateCallout(0, 48_000, -118_000, 134_000, "Comfortable, but feeling of emptiness", Color.FromRgb(139, 176, 131)),
    ];

    private static readonly Typeface NormalTypeface = new("Segoe UI");
    private static readonly Typeface BoldTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public void Draw(DrawingContext dc, OverviewAnnotationContext context)
    {
        if (!visible() || OverviewZoomDefaults.IsTitleOnlyZoom(context.View.Zoom)) return;
        double opacity = IkigaiLayout.OpacityForZoom(context.Frame.Zoom);
        if (opacity <= 0.001) return;

        var viewport = new Rect(context.Size);
        dc.PushOpacity(opacity);
        try
        {
            foreach (var circle in Circles)
            {
                var (cx, cy) = IkigaiLayout.CircleCenter(circle.Circle);
                double r = IkigaiLayout.CircleRadius;
                var rect = context.Project(new WorldRect { X = cx - r, Y = cy - r, W = r * 2, H = r * 2 });
                if (!rect.IntersectsWith(viewport)) continue;
                dc.DrawEllipse(circle.Fill, circle.Stroke,
                    new Point(rect.X + rect.Width * 0.5, rect.Y + rect.Height * 0.5),
                    rect.Width * 0.5, rect.Height * 0.5);
            }

            foreach (var callout in Callouts)
                DrawCallout(dc, context, viewport, callout);

            foreach (var label in Labels)
                DrawPillLabel(dc, context, viewport, label);
        }
        finally
        {
            dc.Pop();
        }
    }

    private static void DrawPillLabel(DrawingContext dc, OverviewAnnotationContext context, Rect viewport, LabelAnchor label)
    {
        var center = ProjectPoint(context, label.WorldX, label.WorldY);
        var formatted = FormatText(label.Text, label.FontSize, label.TextBrush, context.Dpi.PixelsPerDip, label.Bold);
        const double padX = 10, padY = 5;
        double w = formatted.Width + padX * 2;
        double h = formatted.Height + padY * 2;
        var pill = new Rect(center.X - w * 0.5, center.Y - h * 0.5, w, h);
        if (!pill.IntersectsWith(viewport)) return;
        double radius = Math.Min(10, h * 0.5);
        dc.DrawRoundedRectangle(label.PillFill, label.PillBorder, pill, radius, radius);
        dc.DrawText(formatted, new Point(pill.X + padX, pill.Y + padY));
    }

    private static void DrawCallout(DrawingContext dc, OverviewAnnotationContext context, Rect viewport, CalloutAnchor callout)
    {
        var anchor = ProjectPoint(context, callout.AnchorX, callout.AnchorY);
        var target = ProjectPoint(context, callout.LabelX, callout.LabelY);
        var formatted = FormatText(callout.Text, 11, MutedTextBrush, context.Dpi.PixelsPerDip, bold: false);
        formatted.MaxTextWidth = 175;
        formatted.TextAlignment = TextAlignment.Center;
        const double padX = 8, padY = 4;
        double w = formatted.Width + padX * 2;
        double h = formatted.Height + padY * 2;
        var pill = new Rect(target.X - w * 0.5, target.Y - h * 0.5, w, h);
        var bounds = Rect.Union(pill, new Rect(anchor, anchor));
        if (!bounds.IntersectsWith(viewport)) return;

        var elbow = new Point(anchor.X + (target.X - anchor.X) * 0.55, target.Y);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(anchor, isFilled: false, isClosed: false);
            ctx.QuadraticBezierTo(elbow, new Point(
                Math.Clamp(anchor.X, pill.Left + 8, pill.Right - 8),
                target.Y < anchor.Y ? pill.Bottom : pill.Top), isStroked: true, isSmoothJoin: true);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, callout.LeaderPen, geometry);
        dc.DrawEllipse(callout.DotBrush, null, anchor, 3.0, 3.0);
        dc.DrawRoundedRectangle(PillBackground, callout.LeaderPen, pill, 7, 7);
        dc.DrawText(formatted, new Point(pill.X + padX, pill.Y + padY));
    }

    private static Point ProjectPoint(OverviewAnnotationContext context, double worldX, double worldY)
    {
        var dip = context.View.WorldToDip(new CanvasRect(worldX, worldY, 0, 0));
        return new Point(dip.X, dip.Y);
    }

    private static FormattedText FormatText(string value, double size, Brush brush, double pixelsPerDip, bool bold)
        => new(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            bold ? BoldTypeface : NormalTypeface, size, brush, pixelsPerDip);

    private static CircleVisual CreateCircle(IkigaiCircle circle, Color color)
    {
        var fill = Freeze(new SolidColorBrush(Color.FromArgb(22, color.R, color.G, color.B)));
        var stroke = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(175, color.R, color.G, color.B))), 1.5));
        return new CircleVisual(circle, fill, stroke);
    }

    private static LabelAnchor CreateCircleLabel(double wx, double wy, string text, Color color)
    {
        var textBrush = Freeze(new SolidColorBrush(color));
        var border = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(150, color.R, color.G, color.B))), 1.0));
        return new LabelAnchor(wx, wy, text, 12.5, textBrush, PillBackground, border, Bold: true);
    }

    private static CalloutAnchor CreateCallout(double ax, double ay, double lx, double ly, string text, Color color)
    {
        var dot = Freeze(new SolidColorBrush(Color.FromArgb(215, color.R, color.G, color.B)));
        var pen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(155, color.R, color.G, color.B))), 1.0));
        return new CalloutAnchor(ax, ay, lx, ly, text, dot, pen);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
