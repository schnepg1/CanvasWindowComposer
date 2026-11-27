using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

internal readonly record struct AgentPlugNodeLayout(Point Anchor, double Scale = 1)
{
    public const double Width = 228, Height = 84;
    public Rect Node => new(Anchor, new Size(Width * Scale, Height * Scale));
    public Rect PaintBounds => new(Anchor - new Vector(5 * Scale, 5 * Scale), new Size((Width + 6) * Scale, (Height + 6) * Scale));
    public Rect Search => new(Anchor.X + 186 * Scale, Anchor.Y + 8 * Scale, 28 * Scale, 28 * Scale);
    public Rect Pinboard => new(Anchor.X + 8 * Scale, Anchor.Y + 7 * Scale, 30 * Scale, 30 * Scale);
    public Rect Tray => new(Anchor.X + 14 * Scale, Anchor.Y + 41 * Scale, 200 * Scale, 30 * Scale);
    public Rect Eject => new(Tray.Right - 24 * Scale, Tray.Top + 4 * Scale, 20 * Scale, 22 * Scale);
    public Rect Excerpt => new(Tray.X + 9 * Scale, Tray.Y + 2 * Scale, 163 * Scale, 26 * Scale);

    public static AgentPlugNodeLayout For(Point anchor, CanvasViewTransform view) =>
        new(anchor, view.Zoom);

    public static bool TryProject(AgentCablePose pose, CanvasViewTransform view, Rect viewport,
        out AgentPlugNodeLayout layout)
    {
        layout = For(AgentCableRenderer.VisibleEnd(pose, view), view);
        return pose.ShowNode && pose.Trim > 0 && AgentCableRenderer.MeetsLod(view, pose.CardBounds)
            && layout.PaintBounds.IntersectsWith(viewport);
    }
}
