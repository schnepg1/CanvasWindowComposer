using System;
using System.Collections.Generic;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

/// <summary>
/// One monitor reduced to the geometry the terminal drawers need, so the anchoring
/// arithmetic can run without screen objects or window handles.
/// </summary>
internal readonly record struct PlacementMonitor(ScreenRect Bounds, ScreenRect WorkingArea, int DeviceDpi, bool Primary);

/// <summary>
/// Anchoring arithmetic for the mission terminal: which monitor a card's drawer belongs to,
/// how large the mission window is at a given DPI, and where it clamps inside the working
/// area. The hosts keep the window lifetime and the P/Invoke; only the sums live here so
/// they can be exercised without a desktop.
/// </summary>
internal static class TerminalPlacement
{
    // At this size the labelled console switch and every drawer action fit side by side.
    // Below it the drawn card summary takes over, without resizing the terminal grid.
    internal const double MinimumDrawerWidth = 248;
    internal const double MinimumDrawerHeight = 180;

    /// <summary>Size an opening drawer at desktop zoom, independent of the current overview zoom.</summary>
    internal static (double Width, double Height) ExpandedSize(CanvasRect card, double dpi)
    {
        double width = Math.Max(card.Width, SubagentPlacementPlanner.FullCardWidth * dpi);
        // Keep both the persisted world box and its DIP projection above the fold
        // threshold. The two scales can differ on a magnified display.
        double worldMinimum = 180 * AgentCardScale.ForSize(width, double.MaxValue);
        double dipMinimum = 180 * AgentCardScale.ForSize(width / dpi, double.MaxValue);
        double height = Math.Max(card.Height, Math.Ceiling(Math.Max(Math.Max(worldMinimum, dipMinimum * dpi),
            Math.Max(AgentCardScale.TerminalOpenCardHeight, 340 * dpi))));
        // Wide custom cards have taller chrome. Let the same layout determine its insets.
        var layout = AgentCardLayout.FromDip(new CanvasRect(0, 0, width / dpi, height / dpi));
        if (layout.TerminalDrawerRect is { } drawer && drawer.Height < MinimumDrawerHeight + 2)
            height += (MinimumDrawerHeight + 2 - drawer.Height) * dpi;
        return (width, height);
    }

    internal static CanvasRect ProjectDrawer(CanvasViewTransform transform, CanvasRect card)
    {
        var layout = AgentCardLayout.FromDip(transform.WorldToDip(card));
        if (layout.TerminalDrawerRect is not { } drawer) return default;
        return new CanvasRect(transform.Monitor.X + drawer.X * transform.DpiX,
            transform.Monitor.Y + drawer.Y * transform.DpiY,
            drawer.Width * transform.DpiX, drawer.Height * transform.DpiY);
    }

    /// <summary>Intersect in device pixels. Inward rounding keeps the HWND inside both rectangles.</summary>
    internal static ScreenRect? VisibleDrawer(CanvasViewTransform transform, CanvasRect drawer,
        System.Drawing.Rectangle workingArea, ScreenRect? dock = null)
    {
        if (transform.Zoom < 0.35 || drawer.Width <= 0 || drawer.Height <= 0) return null;
        var area = workingArea.IsEmpty ? transform.Monitor :
            new CanvasRect(workingArea.X, workingArea.Y, workingArea.Width, workingArea.Height);
        double x = Math.Ceiling(Math.Max(drawer.X, area.X));
        double y = Math.Ceiling(Math.Max(drawer.Y, area.Y));
        double width = Math.Floor(Math.Min(drawer.Right, area.Right)) - x;
        double bottom = Math.Min(drawer.Bottom, area.Bottom);
        if (dock is { Width: > 0, Height: > 0 } toolbar && toolbar.Left < x + width &&
            toolbar.Right > x && toolbar.Bottom > y)
            bottom = Math.Min(bottom, toolbar.Top);
        double height = Math.Floor(bottom) - y;
        if (width < MinimumDrawerWidth * transform.DpiX || height < MinimumDrawerHeight * transform.DpiY)
            return null;
        return new ScreenRect((int)x, (int)y, (int)width, (int)height);
    }

    /// <summary>The mission window box in DIPs, expanded and collapsed.</summary>
    internal const int ExpandedWidth = 760;
    internal const int ExpandedHeight = 560;
    internal const int CollapsedWidth = 460;
    internal const int CollapsedHeight = 475;

    /// <summary>A card shorter than this cannot show a drawer, so its overlay is dropped.</summary>
    internal const double MinimumCardHeight = 180;

    /// <summary>What placement falls back to when no overlay pass reports a monitor.</summary>
    internal static readonly PlacementMonitor NoMonitor =
        new(new ScreenRect(0, 0, 1920, 1080), new ScreenRect(0, 0, 1920, 1080), 96, true);

    internal static PlacementMonitor FromPass(OverviewOverlay pass)
    {
        var bounds = pass.Screen.Bounds;
        var area = pass.Screen.WorkingArea;
        return new PlacementMonitor(
            new ScreenRect(bounds.X, bounds.Y, bounds.Width, bounds.Height),
            new ScreenRect(area.X, area.Y, area.Width, area.Height),
            pass.DeviceDpi,
            pass.Screen.Primary);
    }

    /// <summary>Area of a card rect that falls inside the monitor, in screen pixels.</summary>
    internal static double Overlap(double left, double top, double width, double height, ScreenRect area) =>
        Math.Max(0, Math.Min(left + width, area.Right) - Math.Max(left, area.Left))
        * Math.Max(0, Math.Min(top + height, area.Bottom) - Math.Max(top, area.Top));

    /// <summary>
    /// Index of the monitor showing most of the card, or -1 when there is none. A card that
    /// overlaps nothing reports the first monitor, whose zero overlap the caller treats as
    /// "the card has scrolled off the canvas".
    /// </summary>
    internal static int MonitorFor(double left, double top, double width, double height,
        IReadOnlyList<PlacementMonitor> monitors)
    {
        int best = -1;
        double bestOverlap = 0;
        for (int i = 0; i < monitors.Count; i++)
        {
            double overlap = Overlap(left, top, width, height, monitors[i].WorkingArea);
            if (best < 0 || overlap > bestOverlap)
            {
                best = i;
                bestOverlap = overlap;
            }
        }
        return best;
    }

    /// <summary>The monitor the agent terminal drawers anchor to: primary, else the first.</summary>
    internal static PlacementMonitor PrimaryPlacement(IReadOnlyList<PlacementMonitor> monitors)
    {
        for (int i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].Primary) return monitors[i];
        }
        return monitors.Count > 0 ? monitors[0] : NoMonitor;
    }

    /// <summary>
    /// The mission window rect: the expanded or collapsed box scaled by the monitor DPI,
    /// shrunk when it would exceed the working area, then clamped so it stays inside it.
    /// </summary>
    internal static ScreenRect MissionWindowRect(ScreenRect area, int deviceDpi, double left, double top, bool collapsed)
    {
        double dpi = deviceDpi / 96.0;
        int width = Math.Min(area.Width, (int)Math.Round((collapsed ? CollapsedWidth : ExpandedWidth) * dpi));
        int height = Math.Min(area.Height, (int)Math.Round((collapsed ? CollapsedHeight : ExpandedHeight) * dpi));
        int x = (int)Math.Clamp(left, area.Left, area.Right - width);
        int y = (int)Math.Clamp(top, area.Top, area.Bottom - height);
        return new ScreenRect(x, y, width, height);
    }

    /// <summary>True when the card is too short to hold a terminal drawer.</summary>
    internal static bool CardTooShortToDraw(double top, double bottom) =>
        Math.Abs(bottom - top) < MinimumCardHeight;
}
