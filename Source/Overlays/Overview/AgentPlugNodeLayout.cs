using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

internal readonly record struct AgentPlugNodeLayout(Point Anchor)
{
    public const double Width = 228, Height = 84;
    public Rect Node => new(Anchor, new Size(Width, Height));
    public Rect PaintBounds => new(Anchor - new Vector(5, 5), new Size(Width + 6, Height + 6));
    public Rect Search => new(Anchor.X + 186, Anchor.Y + 8, 28, 28);
    public Rect Pinboard => new(Anchor.X + 8, Anchor.Y + 7, 30, 30);
    public Rect Tray => new(Anchor.X + 14, Anchor.Y + 41, 200, 30);
    public Rect Eject => new(Tray.Right - 24, Tray.Top + 4, 20, 22);
    public Rect Excerpt => new(Tray.X + 9, Tray.Y + 2, 163, 26);

    public static bool TryProject(AgentCablePose pose, CanvasViewTransform view, Rect viewport,
        out AgentPlugNodeLayout layout)
    {
        layout = new(AgentCableRenderer.VisibleEnd(pose, view));
        return pose.ShowNode && pose.Trim > 0 && AgentCableRenderer.MeetsLod(view, pose.CardBounds)
            && layout.PaintBounds.IntersectsWith(viewport);
    }
}
