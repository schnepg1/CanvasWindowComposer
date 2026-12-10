using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal static class AgentPlugRenderer
{
    private const double TooltipMargin = 8;
    private const double TooltipMaximumWidth = 220;
    private static readonly Brush Fill = Freeze(new SolidColorBrush(Color.FromRgb(30, 34, 46)));
    private static readonly Pen Border = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(113, 124, 150)), 1));
    private static readonly Brush GlyphFill = Freeze(new SolidColorBrush(Color.FromRgb(225, 231, 243)));
    private static readonly Geometry GearGlyph = CreateGearGlyph();
    private static readonly Pen[] SocketRings = AgentCardLayout.PlugSockets
        .Select(socket => Freeze(new Pen(new SolidColorBrush(socket.Color), 1.5))).ToArray();

    public static void Draw(DrawingContext dc, AgentCardLayout layout, Rect gear, AgentPlugAnimationSample sample)
    {
        foreach (var socket in AgentCardLayout.PlugSockets)
        {
            double progress = sample.Socket(socket.Kind);
            if (progress <= 0) continue;
            var center = layout.SocketCenter(socket, progress);
            var ring = SocketRings[(int)socket.Kind];
            double radius = AgentCardLayout.SocketRadius - ring.Thickness / 2;
            dc.PushOpacity(Math.Clamp(progress, 0, 1));
            dc.DrawEllipse(Fill, ring, center, radius, radius);
            dc.DrawEllipse(ring.Brush, null, center, 2, 2);
            dc.Pop();
        }

        DrawPanel(dc, gear, 6);
        // The badge grows with the card, so the glyph rotates and scales around the badge center.
        double badgeScale = gear.Width / AgentCardLayout.PlugGearSize;
        dc.PushTransform(new TranslateTransform(gear.Left + gear.Width / 2, gear.Top + gear.Height / 2));
        dc.PushTransform(new RotateTransform(90 * sample.Gear));
        dc.PushTransform(new ScaleTransform(badgeScale, badgeScale));
        dc.DrawGeometry(GlyphFill, null, GearGlyph);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    public static void DrawTooltip(DrawingContext dc, OverviewAnnotationContext context, Rect anchor, string label)
    {
        var viewport = new Rect(context.Size);
        anchor.Intersect(viewport);
        double width = Math.Min(TooltipMaximumWidth, viewport.Width - 2 * TooltipMargin);
        if (anchor.IsEmpty || width <= 2 * TooltipMargin) return;

        var text = context.Text(label, 12, GlyphFill);
        text.MaxTextWidth = width - 2 * TooltipMargin;
        var size = new Size(Math.Min(width, text.Width + 2 * TooltipMargin), text.Height + 2 * TooltipMargin);
        if (TooltipBounds(viewport, anchor, size) is not { } bounds) return;

        DrawPanel(dc, bounds, 6);
        dc.DrawText(text, new Point(bounds.Left + TooltipMargin, bounds.Top + TooltipMargin));
    }

    internal static Rect? TooltipBounds(Rect viewport, Rect anchor, Size size)
    {
        viewport.Inflate(-TooltipMargin, -TooltipMargin);
        if (viewport.IsEmpty || size.Width > viewport.Width || size.Height > viewport.Height) return null;

        double x = anchor.Left + (anchor.Width - size.Width) / 2;
        double y = anchor.Top - TooltipMargin - size.Height;
        if (y < viewport.Top) y = anchor.Bottom + TooltipMargin;
        return new Rect(Math.Clamp(x, viewport.Left, viewport.Right - size.Width),
            Math.Clamp(y, viewport.Top, viewport.Bottom - size.Height), size.Width, size.Height);
    }

    private static void DrawPanel(DrawingContext dc, Rect bounds, double radius)
    {
        bounds.Inflate(-0.5, -0.5);
        dc.DrawRoundedRectangle(Fill, Border, bounds, radius, radius);
    }

    private static Geometry CreateGearGlyph()
    {
        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            const int teeth = 7;
            for (int i = 0; i < teeth * 4; i++)
            {
                double angle = (i - 1.5) * Math.Tau / (teeth * 4);
                double radius = i % 4 is 1 or 2 ? 7 : 5.25;
                var point = new Point(radius * Math.Cos(angle), radius * Math.Sin(angle));
                if (i == 0) path.BeginFigure(point, isFilled: true, isClosed: true);
                else path.LineTo(point, isStroked: true, isSmoothJoin: false);
            }
        }
        return Freeze(new GeometryGroup
        {
            Children = { outline, new EllipseGeometry(new Point(), 2.5, 2.5) }
        });
    }

    internal static T Freeze<T>(T resource) where T : Freezable
    {
        resource.Freeze();
        return resource;
    }
}
