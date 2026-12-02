using System;
using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal readonly record struct AgentPlugNodeLayout(Point Anchor, double Scale = 1, Point? CableContact = null)
{
    public const double Width = 228, Height = 84;
    private const double PaintMargin = 5;
    private const double OwnerGap = 12;

    public Rect Node => new(Anchor, new Size(Width * Scale, Height * Scale));
    public Rect PaintBounds
    {
        get
        {
            var bounds = Node;
            bounds.Inflate(PaintMargin * Scale, PaintMargin * Scale);
            return bounds;
        }
    }

    public Point Connection => CableContact ?? Anchor;
    public Rect Search => new(Anchor.X + 176 * Scale, Anchor.Y + 8 * Scale, 28 * Scale, 28 * Scale);
    public Rect Pinboard => new(Anchor.X + 8 * Scale, Anchor.Y + 7 * Scale, 30 * Scale, 30 * Scale);
    public Rect Grip => new(Anchor.X + 207 * Scale, Anchor.Y + 8 * Scale, 18 * Scale, 28 * Scale);
    public Rect Tray => new(Anchor.X + 14 * Scale, Anchor.Y + 41 * Scale, 200 * Scale, 30 * Scale);
    public Rect Eject => new(Tray.Right - 24 * Scale, Tray.Top + 4 * Scale, 20 * Scale, 22 * Scale);
    public Rect Excerpt => new(Tray.X + 9 * Scale, Tray.Y + 2 * Scale, 163 * Scale, 26 * Scale);

    public static AgentPlugNodeLayout For(AgentCablePose pose, CanvasViewTransform view)
    {
        var owner = AgentCardLayout.FromDip(view.WorldToDip(pose.CardBounds));
        var socket = AgentCardLayout.PlugSockets[(int)pose.Key.Kind];
        var source = owner.SocketCenter(socket, pose.SocketProgress);
        var rawEnd = AgentCableRenderer.Project(view, pose.Path.AtDistance(pose.VisibleLength));
        var reference = AgentCableRenderer.Project(view, pose.PlacementReference ?? pose.Path.Curve.End);
        var layout = Place(rawEnd, reference, view.Zoom, owner.Card, socket.Normal);
        var node = layout.Node;
        return layout with { CableContact = new(Math.Clamp(source.X, node.Left, node.Right),
            Math.Clamp(source.Y, node.Top, node.Bottom)) };
    }

    public static CanvasPoint AdjacentOrigin(CanvasRect bounds, AgentPlugKind kind, CanvasViewTransform view)
    {
        var owner = AgentCardLayout.FromDip(view.WorldToDip(bounds));
        var socket = AgentCardLayout.PlugSockets[(int)kind];
        var source = owner.SocketCenter(socket, 1);
        double gap = OwnerGap + PaintMargin * view.Zoom;
        double width = Width * view.Zoom, height = Height * view.Zoom;
        // Keep the two bottom sockets' default trays side by side.
        var anchor = socket.Normal.Y switch
        {
            < 0 => new Point(source.X - width / 2, source.Y - gap - height),
            > 0 when socket.Normal.X > 0 => new Point(Math.Max(source.X, owner.Card.Left + (owner.Card.Width + width) / 2) + gap,
                source.Y + gap),
            > 0 => new Point(source.X - width / 2, source.Y + gap),
            _ when socket.Normal.X < 0 => new Point(source.X - gap - width, source.Y - height / 2),
            _ => new Point(source.X + gap, source.Y - height / 2)
        };
        return ToWorld(view, anchor);
    }

    public static CanvasPoint ClearOwner(CanvasPoint desired, CanvasPoint reference, CanvasRect bounds,
        AgentPlugKind kind, CanvasViewTransform view)
    {
        var owner = AgentCardLayout.FromDip(view.WorldToDip(bounds));
        var normal = AgentCardLayout.PlugSockets[(int)kind].Normal;
        var projected = AgentCableRenderer.Project(view, desired);
        var layout = Place(projected, AgentCableRenderer.Project(view, reference), view.Zoom, owner.Card, normal);
        return layout.Anchor == projected ? desired : ToWorld(view, layout.Anchor);
    }

    public static CanvasPoint ToWorld(CanvasViewTransform view, Point dip) =>
        view.LocalToWorld(view.DipToLocal(new CanvasPoint(dip.X, dip.Y)));

    private static AgentPlugNodeLayout Place(Point desired, Point reference, double scale, Rect owner, Vector normal)
    {
        var layout = new AgentPlugNodeLayout(desired, scale);
        owner.Inflate(OwnerGap, OwnerGap);
        var paint = layout.PaintBounds;
        if (paint.Right <= owner.Left || paint.Left >= owner.Right
            || paint.Bottom <= owner.Top || paint.Top >= owner.Bottom)
            return layout;

        var referencePaint = new AgentPlugNodeLayout(reference, scale).PaintBounds;
        double top = referencePaint.Bottom - owner.Top, bottom = owner.Bottom - referencePaint.Top;
        double left = referencePaint.Right - owner.Left, right = owner.Right - referencePaint.Left;
        double nearest = Math.Min(Math.Min(top, bottom), Math.Min(left, right));
        // Prefer the socket's side on a tie, and follow the target while the cable is partially shown.
        var shift = (nearest, normal.X, normal.Y) switch
        {
            (var distance, _, < 0) when distance == top => new Vector(0, owner.Top - paint.Bottom),
            (var distance, _, > 0) when distance == bottom => new Vector(0, owner.Bottom - paint.Top),
            (var distance, < 0, _) when distance == left => new Vector(owner.Left - paint.Right, 0),
            (var distance, > 0, _) when distance == right => new Vector(owner.Right - paint.Left, 0),
            _ when nearest == top => new Vector(0, owner.Top - paint.Bottom),
            _ when nearest == bottom => new Vector(0, owner.Bottom - paint.Top),
            _ when nearest == left => new Vector(owner.Left - paint.Right, 0),
            _ => new Vector(owner.Right - paint.Left, 0)
        };
        return layout with { Anchor = desired + shift };
    }

    public static bool TryProject(AgentCablePose pose, CanvasViewTransform view, Rect viewport,
        out AgentPlugNodeLayout layout)
    {
        layout = For(pose, view);
        return pose.ShowNode && pose.Trim > 0 && AgentCableRenderer.MeetsLod(view, pose.CardBounds)
            && layout.PaintBounds.IntersectsWith(viewport);
    }
}
