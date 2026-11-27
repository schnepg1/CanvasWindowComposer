using System;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.AgentPlugRenderer;

namespace CanvasDesktop;

internal readonly record struct AgentCableKey(Guid CardId, AgentPlugKind Kind);

internal sealed record AgentCablePose(AgentCableKey Key, CanvasRect CardBounds, AgentCablePath Path,
    double Trim, double SocketProgress, double SocketCorrection, bool ShowNode, bool Animated, long? PulseStart)
{
    public double VisibleLength => Path.Length * Trim;
}

internal static class AgentCableRenderer
{
    private const double ShadowOffset = 2;
    private const double PulseSpacing = 64;
    private static readonly Pen Shadow = MakePen(Color.FromArgb(120, 0, 0, 0), 10);
    private static readonly Pen Sheath = MakePen(Color.FromRgb(22, 24, 33), 7);
    private static readonly Pen[] Glows = AgentCardLayout.PlugSockets.Select(s =>
        MakePen(Color.FromArgb(95, s.Color.R, s.Color.G, s.Color.B), 5)).ToArray();
    private static readonly Pen[] Cores = AgentCardLayout.PlugSockets.Select(s => MakePen(s.Color, 2.5)).ToArray();
    private static readonly Pen Pulse = MakePen(Color.FromArgb(180, 255, 255, 255), 2.5);
    private static readonly TranslateTransform ShadowShift = Freeze(new TranslateTransform(0, ShadowOffset));

    public static Point Project(CanvasViewTransform view, CanvasPoint world)
    {
        var dip = view.LocalToDip(view.WorldToLocal(world));
        return new(dip.X, dip.Y);
    }

    public static bool MeetsLod(CanvasViewTransform view, CanvasRect bounds) =>
        AgentCardLayout.FromDip(view.WorldToDip(bounds)).HasCardControls;

    public static Point VisibleEnd(AgentCablePose pose, CanvasViewTransform view) =>
        Project(view, pose.Path.AtDistance(pose.VisibleLength));

    public static Rect ControlBounds(AgentCablePose pose, CanvasViewTransform view)
    {
        var curve = pose.Path.Curve;
        var bounds = new Rect(Project(view, curve.Start), Project(view, curve.End));
        bounds.Union(Project(view, curve.Control1));
        bounds.Union(Project(view, curve.Control2));
        bounds.Union(ProjectDistance(pose, view, 0));
        bounds.Inflate(5, 5 + ShadowOffset);
        if (pose.ShowNode)
        {
            // The trimmed endpoint can move anywhere inside the control hull.
            bounds.Width += AgentPlugNodeRenderer.Width * view.Zoom;
            bounds.Height += AgentPlugNodeRenderer.Height * view.Zoom;
        }
        return bounds;
    }

    public static Point ProjectDistance(AgentCablePose pose, CanvasViewTransform view, double distance)
    {
        var point = Project(view, pose.Path.AtDistance(distance));
        double correctionLength = Math.Min(24 * view.DpiX / view.Zoom, pose.VisibleLength);
        if (correctionLength <= 0 || distance >= correctionLength || pose.SocketCorrection <= 0) return point;
        var layout = AgentCardLayout.FromDip(view.WorldToDip(pose.CardBounds));
        var socket = AgentCardLayout.PlugSockets[(int)pose.Key.Kind];
        var center = layout.SocketCenter(socket, pose.SocketProgress);
        var worldAnchor = AgentCardLayout.SocketWorldAnchor(pose.CardBounds, pose.Key.Kind);
        if (distance == 0 && pose.SocketCorrection == 1 && pose.Path.Curve.Start == worldAnchor) return center;
        var correction = center - Project(view, worldAnchor);
        double factor = 1 - distance / correctionLength;
        return point + correction * (pose.SocketCorrection * factor * factor);
    }

    public static void Draw(DrawingContext dc, OverviewAnnotationContext context, AgentCablePose pose)
    {
        if (pose.VisibleLength <= 0) return;
        var view = context.View;
        var path = Geometry(pose, view, 0, pose.VisibleLength);
        int kind = (int)pose.Key.Kind;
        dc.PushTransform(ShadowShift);
        dc.DrawGeometry(null, Shadow, path);
        dc.Pop();
        dc.DrawGeometry(null, Sheath, path);
        dc.DrawGeometry(null, Glows[kind], path);
        dc.DrawGeometry(null, Cores[kind], path);

        if (pose.PulseStart is not { } start) return;
        double phase = ((context.Timestamp - start) * 0.16) % PulseSpacing;
        double halfLength = 7 * view.DpiX / view.Zoom;
        var viewport = new Rect(context.Size);
        viewport.Inflate(14, 14);
        // Skip pulse centers on offscreen segments, including very long persisted deployments.
        double lastCenter = double.NegativeInfinity;
        double from = 0;
        var previous = ProjectDistance(pose, view, 0);
        for (int i = 1; i <= AgentCablePath.Segments && from < pose.VisibleLength; i++)
        {
            double to = Math.Min(pose.VisibleLength, pose.Path.Distance(i));
            var point = ProjectDistance(pose, view, to);
            if (ClipSegment(viewport, previous, point, out double enter, out double exit))
            {
                double visibleFrom = double.Lerp(from, to, enter);
                double visibleTo = double.Lerp(from, to, exit);
                double firstCenter = phase + Math.Ceiling((visibleFrom - halfLength - phase) / PulseSpacing) * PulseSpacing;
                for (double center = Math.Max(lastCenter + PulseSpacing, firstCenter); center <= visibleTo + halfLength; center += PulseSpacing)
                {
                    if (center < 0 || center > pose.VisibleLength) continue;
                    dc.DrawGeometry(null, Pulse, Geometry(pose, view, Math.Max(0, center - halfLength),
                        Math.Min(pose.VisibleLength, center + halfLength)));
                    lastCenter = center;
                }
            }
            from = to;
            previous = point;
        }
    }

    private static bool ClipSegment(Rect viewport, Point start, Point end, out double enter, out double exit)
    {
        enter = 0;
        exit = 1;
        return ClipAxis(viewport.Left, viewport.Right, start.X, end.X, ref enter, ref exit)
            && ClipAxis(viewport.Top, viewport.Bottom, start.Y, end.Y, ref enter, ref exit);
    }

    private static bool ClipAxis(double low, double high, double start, double end, ref double enter, ref double exit)
    {
        if (start == end) return start >= low && start <= high;
        double a = (low - start) / (end - start), b = (high - start) / (end - start);
        enter = Math.Max(enter, Math.Min(a, b));
        exit = Math.Min(exit, Math.Max(a, b));
        return enter <= exit;
    }

    private static StreamGeometry Geometry(AgentCablePose pose, CanvasViewTransform view, double from, double to)
    {
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(ProjectDistance(pose, view, from), false, false);
            // Shorten the sampling spacing through the socket correction even for long cables.
            double correction = Math.Min(24 * view.DpiX / view.Zoom, pose.VisibleLength);
            int sample = 1, step = 1;
            while (sample <= AgentCablePath.Segments || step <= 4)
            {
                double pathDistance = sample <= AgentCablePath.Segments ? pose.Path.Distance(sample) : double.PositiveInfinity;
                double socketDistance = step <= 4 ? correction * step / 4 : double.PositiveInfinity;
                double next = Math.Min(pathDistance, socketDistance);
                if (next >= to) break;
                if (next > from) path.LineTo(ProjectDistance(pose, view, next), true, true);
                if (pathDistance == next) sample++;
                if (socketDistance == next) step++;
            }
            path.LineTo(ProjectDistance(pose, view, to), true, true);
        }
        return Freeze(geometry);
    }

    private static Pen MakePen(Color color, double width) => Freeze(new Pen(Freeze(new SolidColorBrush(color)), width)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round,
        LineJoin = PenLineJoin.Round
    });
}
