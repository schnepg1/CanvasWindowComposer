using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.Overlays.AgentPlugRenderer;

namespace CanvasDesktop.Overlays;

internal enum AgentContextHeader { Pinboard, Search }
internal readonly record struct AgentContextCircle(CanvasPoint Center, double Radius, bool Highlighted = false);

internal readonly record struct AgentContextPanelLayout(Rect Bounds, Rect Confirm, Rect Cancel)
{
    public static AgentContextPanelLayout Create(Rect workingArea)
    {
        const double margin = 12, buttonWidth = 104, buttonHeight = 28, gap = 8;
        double width = Math.Min(384, workingArea.Width - 2 * margin);
        double height = Math.Min(72, workingArea.Height - 2 * margin);
        if (width <= 0 || height <= 0) return new(Rect.Empty, Rect.Empty, Rect.Empty);

        var panel = new Rect(workingArea.Left + (workingArea.Width - width) / 2,
            workingArea.Bottom - margin - height, width, height);
        if (width < 2 * buttonWidth + gap + 2 * margin || height < 66)
            return new(panel, Rect.Empty, Rect.Empty);

        var cancel = new Rect(panel.Right - margin - buttonWidth, panel.Bottom - 8 - buttonHeight,
            buttonWidth, buttonHeight);
        var confirm = new Rect(cancel.Left - gap - buttonWidth, cancel.Top, buttonWidth, buttonHeight);
        return new(panel, confirm, cancel);
    }

    public AgentContextPanelHit Hit(Point point)
    {
        if (Confirm.Contains(point)) return AgentContextPanelHit.Confirm;
        if (Cancel.Contains(point)) return AgentContextPanelHit.Cancel;
        return Bounds.Contains(point) ? AgentContextPanelHit.Panel : AgentContextPanelHit.None;
    }
}

internal static class AgentContextRadiusOverlay
{
    private static readonly Color ContextColor = AgentCardLayout.PlugSockets[(int)AgentPlugKind.Context].Color;
    private static readonly Brush Accent = Freeze(new SolidColorBrush(ContextColor));
    private static readonly Brush Panel = Freeze(new SolidColorBrush(Color.FromRgb(25, 28, 39)));
    private static readonly Brush Button = Freeze(new SolidColorBrush(Color.FromRgb(45, 51, 66)));
    private static readonly Pen Passive = Freeze(new Pen(Freeze(new SolidColorBrush(
        Color.FromArgb(125, ContextColor.R, ContextColor.G, ContextColor.B))), 1));
    private static readonly Pen Highlight = Freeze(new Pen(Accent, 1.5));
    private static readonly Pen Active = Freeze(new Pen(Accent, 2));
    private static readonly Pen HandleOutline = Freeze(new Pen(Panel, 2));
    private const double HandleRadius = 6;

    internal static Rect Project(AgentContextCircle circle, CanvasViewTransform view)
    {
        var center = view.LocalToDip(view.WorldToLocal(circle.Center));
        double xRadius = circle.Radius * view.Zoom / view.DpiX;
        double yRadius = circle.Radius * view.Zoom / view.DpiY;
        return new(center.X - xRadius, center.Y - yRadius, xRadius * 2, yRadius * 2);
    }

    internal static bool HitHandle(CanvasPoint center, CanvasViewTransform view, Point point)
    {
        var dip = view.LocalToDip(view.WorldToLocal(center));
        return (point - new Point(dip.X, dip.Y)).LengthSquared <= HandleRadius * HandleRadius;
    }

    public static void DrawPassive(DrawingContext dc, OverviewAnnotationContext context)
    {
        foreach (var circle in context.Frame.AgentContextCircles)
            DrawCircle(dc, Project(circle, context.View), circle.Highlighted ? Highlight : Passive);
    }

    public static void DrawModal(DrawingContext dc, OverviewAnnotationContext context)
    {
        if (context.Frame.AgentContextDraft is not { } circle) return;
        DrawCircle(dc, Project(circle, context.View), Active);
        var center = context.View.LocalToDip(context.View.WorldToLocal(circle.Center));
        dc.DrawEllipse(Accent, HandleOutline, new Point(center.X, center.Y), HandleRadius, HandleRadius);

        if (context.Frame.AgentContextPanel is not { } panel || panel.Bounds.IsEmpty) return;
        dc.PushClip(new RectangleGeometry(panel.Bounds));
        dc.DrawRoundedRectangle(Panel, Highlight, panel.Bounds, 10, 10);
        var radius = circle.Radius.ToString("0.#", CultureInfo.CurrentUICulture);
        dc.DrawText(context.Text($"Radius {radius}", 13, Brushes.White), new(panel.Bounds.X + 12, panel.Bounds.Y + 5));
        if (context.Frame.AgentContextMessage is { } message && panel.Bounds.Width > 24)
        {
            var hint = context.Text(message, 11, Brushes.White);
            hint.MaxTextWidth = panel.Bounds.Width - 24;
            hint.MaxLineCount = 1;
            hint.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(hint, new(panel.Bounds.X + 12, panel.Bounds.Y + 22));
        }
        DrawButton(dc, context, panel.Confirm, "Übernehmen", Accent, Panel);
        DrawButton(dc, context, panel.Cancel, "Abbrechen", Button, Brushes.White);
        dc.Pop();
    }

    private static void DrawCircle(DrawingContext dc, Rect bounds, Pen pen) =>
        dc.DrawEllipse(null, pen, new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2),
            bounds.Width / 2, bounds.Height / 2);

    private static void DrawButton(DrawingContext dc, OverviewAnnotationContext context,
        Rect bounds, string label, Brush fill, Brush foreground)
    {
        if (bounds.IsEmpty) return;
        var text = context.Text(label, 12, foreground);
        dc.DrawRoundedRectangle(fill, null, bounds, 5, 5);
        dc.DrawText(text, new(bounds.X + (bounds.Width - text.Width) / 2,
            bounds.Y + (bounds.Height - text.Height) / 2));
    }
}
