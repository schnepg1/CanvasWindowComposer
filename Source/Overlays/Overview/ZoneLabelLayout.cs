using System;
using System.Collections.Generic;

namespace CanvasDesktop.Overlays;

internal readonly record struct ZoneLabelRect(double X, double Y, double Width, double Height)
{
    public bool Contains(double x, double y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
}

internal readonly record struct ZoneLabelPresentation(
    ZoneLabelRect Rect,
    double CenterProgress,
    double TitleOpacity,
    double FontSize,
    bool ShowMetadata,
    bool IsMicroBeacon,
    ZoneLabelRect BeaconDipRect)
{
    public bool IsTitleOnly { get; init; }
    public bool HidesContents => IsMicroBeacon || IsTitleOnly;
}

/// <summary>Shared physical-pixel layout for rendering and hit testing zone headers.</summary>
internal static class ZoneLabelLayout
{
    public static ZoneView? HitMicroBeacon(IReadOnlyList<ZoneView> zones, CanvasViewTransform view, CanvasPoint position)
    {
        for (int i = zones.Count - 1; i >= 0; i--)
            if (GetPresentation(zones[i].Bounds, view) is { IsMicroBeacon: true } beacon
                && beacon.Rect.Contains(position.X, position.Y))
                return zones[i];
        return null;
    }

    public static ZoneLabelRect? Get(WorldRect bounds, double camX, double camY, double zoom,
        ScreenRect monitor, double dpiX, double dpiY)
        => Get(bounds, new CanvasViewTransform(camX, camY, zoom,
            new(monitor.X, monitor.Y, monitor.Width, monitor.Height), dpiX, dpiY));

    public static ZoneLabelRect? Get(WorldRect bounds, CanvasViewTransform view)
        => GetPresentation(bounds, view) is { IsMicroBeacon: false, TitleOpacity: > 0.01 } title
            ? title.Rect : null;

    internal static bool IsMicroBeacon(double dipWidth, double dipHeight)
        => Math.Max(dipWidth, dipHeight) < OverviewZoomDefaults.ZoneMicroBeaconThreshold;

    public static ZoneLabelPresentation? GetPresentation(WorldRect bounds, CanvasViewTransform view)
    {
        var rect = view.WorldToLocal(new CanvasRect(bounds.X, bounds.Y, bounds.W, bounds.H));
        double x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height;
        var monitor = view.Monitor;
        double dpiX = view.DpiX, dpiY = view.DpiY;
        if (x >= monitor.Width || y >= monitor.Height || x + width <= 0 || y + height <= 0) return null;

        double projW = width / dpiX;
        double projH = height / dpiY;
        bool titleOnly = OverviewZoomDefaults.IsTitleOnlyZoom(view.Zoom);
        bool isMicroBeacon = !titleOnly && IsMicroBeacon(projW, projH);

        double beaconW = isMicroBeacon ? Math.Max(projW, OverviewZoomDefaults.ZoneMicroBeaconMinSize) : projW;
        double beaconH = isMicroBeacon ? Math.Max(projH, OverviewZoomDefaults.ZoneMicroBeaconMinSize) : projH;
        double dipCenterX = (x + width / 2.0) / dpiX;
        double dipCenterY = (y + height / 2.0) / dpiY;
        var beaconDipRect = new ZoneLabelRect(
            dipCenterX - beaconW / 2.0,
            dipCenterY - beaconH / 2.0,
            beaconW,
            beaconH);

        if (titleOnly)
            return GetTitleOnlyPresentation(bounds, view, x, y, width, height, dpiX, dpiY, beaconDipRect);

        if (projW >= OverviewZoomDefaults.ZoneCenterTransitionMaxWidth)
        {
            double labelX = Math.Max(4 * dpiX, x + 10 * dpiX);
            double labelY = y - 34 * dpiY;
            if (labelY + 28 * dpiY <= 0) return null;
            var header = new ZoneLabelRect(labelX, labelY, Math.Min(284 * dpiX, width - 8 * dpiX), 28 * dpiY);
            return new ZoneLabelPresentation(header, 0.0, 1.0, 13.0, true, false, beaconDipRect);
        }

        double tRaw = Math.Clamp(
            (OverviewZoomDefaults.ZoneCenterTransitionMaxWidth - projW)
            / (OverviewZoomDefaults.ZoneCenterTransitionMaxWidth - OverviewZoomDefaults.ZoneCenterTransitionMinWidth),
            0.0, 1.0);
        double centerProgress = tRaw * tRaw * (3.0 - 2.0 * tRaw);

        double fadeRaw = Math.Clamp(
            (projW - OverviewZoomDefaults.ZoneTitleFadeEndWidth)
            / (OverviewZoomDefaults.ZoneTitleFadeStartWidth - OverviewZoomDefaults.ZoneTitleFadeEndWidth),
            0.0, 1.0);
        double heightFade = Math.Clamp((projH - 22.0) / 18.0, 0.0, 1.0);
        double titleOpacity = fadeRaw * fadeRaw * (3.0 - 2.0 * fadeRaw) * heightFade;

        double topX = Math.Max(4.0 * dpiX, x + 10.0 * dpiX);
        double topY = y - 34.0 * dpiY;
        double topW = Math.Max(24.0 * dpiX, Math.Min(284.0 * dpiX, width - 8.0 * dpiX));
        double topH = 28.0 * dpiY;

        double centerW = Math.Max(24.0 * dpiX, width * OverviewZoomDefaults.ZoneCenteredTitleWidthFraction);
        double centerH = Math.Clamp(height * 0.45, 24.0 * dpiY, 36.0 * dpiY);
        double centerX = x + (width - centerW) / 2.0;
        double centerY = y + (height - centerH) / 2.0;

        double lerpX = topX + (centerX - topX) * centerProgress;
        double lerpY = topY + (centerY - topY) * centerProgress;
        double lerpW = topW + (centerW - topW) * centerProgress;
        double lerpH = topH + (centerH - topH) * centerProgress;

        if (isMicroBeacon)
        {
            var beaconPx = new ZoneLabelRect(
                beaconDipRect.X * dpiX,
                beaconDipRect.Y * dpiY,
                beaconDipRect.Width * dpiX,
                beaconDipRect.Height * dpiY);
            return new ZoneLabelPresentation(beaconPx, 1.0, 0.0, 16.0, false, true, beaconDipRect);
        }

        double fontSize = 13.0 + 3.5 * centerProgress;
        var interpolated = new ZoneLabelRect(lerpX, lerpY, lerpW, lerpH);
        return new ZoneLabelPresentation(interpolated, centerProgress, titleOpacity, fontSize, centerProgress < 0.35, false, beaconDipRect);
    }

    private static ZoneLabelPresentation GetTitleOnlyPresentation(WorldRect bounds, CanvasViewTransform view,
        double x, double y, double width, double height, double dpiX, double dpiY, ZoneLabelRect beaconDipRect)
    {
        // Anchor the title layout at the threshold. It uses the same projected-width
        // transition as above the threshold, so there is no jump at the boundary.
        double anchorZoom = OverviewZoomDefaults.ZoneTitleOnlyZoom;
        double scale = view.Zoom / anchorZoom;
        double inverseScale = anchorZoom / view.Zoom;
        double anchorW = width * inverseScale;
        double anchorH = height * inverseScale;
        double anchorX = (x + view.Monitor.X) * inverseScale - view.Monitor.X;
        double anchorY = (y + view.Monitor.Y) * inverseScale - view.Monitor.Y;
        double anchorProjW = anchorW / dpiX;

        double centeredW = Math.Max(24.0 * dpiX,
            anchorW * OverviewZoomDefaults.ZoneCenteredTitleWidthFraction);
        double centeredH = Math.Clamp(anchorH * 0.45, 24.0 * dpiY, 36.0 * dpiY);
        double centeredX = anchorX + (anchorW - centeredW) / 2.0;
        double centeredY = anchorY + (anchorH - centeredH) / 2.0;
        var centeredRect = new ZoneLabelRect(centeredX, centeredY, centeredW, centeredH);

        double anchorProgress;
        double anchorFontSize;
        ZoneLabelRect anchorRect;
        if (anchorProjW >= OverviewZoomDefaults.ZoneCenterTransitionMaxWidth)
        {
            anchorProgress = 0.0;
            anchorFontSize = 13.0;
            double labelX = Math.Max(4.0 * dpiX, anchorX + 10.0 * dpiX);
            double labelY = anchorY - 34.0 * dpiY;
            anchorRect = new ZoneLabelRect(labelX, labelY,
                Math.Max(24.0 * dpiX, Math.Min(284.0 * dpiX, anchorW - 8.0 * dpiX)), 28.0 * dpiY);
        }
        else
        {
            double tRaw = Math.Clamp(
                (OverviewZoomDefaults.ZoneCenterTransitionMaxWidth - anchorProjW)
                / (OverviewZoomDefaults.ZoneCenterTransitionMaxWidth - OverviewZoomDefaults.ZoneCenterTransitionMinWidth),
                0.0, 1.0);
            anchorProgress = tRaw * tRaw * (3.0 - 2.0 * tRaw);
            anchorFontSize = 13.0 + 3.5 * anchorProgress;
            double topX = Math.Max(4.0 * dpiX, anchorX + 10.0 * dpiX);
            double topY = anchorY - 34.0 * dpiY;
            double topW = Math.Max(24.0 * dpiX, Math.Min(284.0 * dpiX, anchorW - 8.0 * dpiX));
            double topH = 28.0 * dpiY;
            anchorRect = new ZoneLabelRect(
                topX + (centeredX - topX) * anchorProgress,
                topY + (centeredY - topY) * anchorProgress,
                topW + (centeredW - topW) * anchorProgress,
                topH + (centeredH - topH) * anchorProgress);
        }

        // Continue the slide into the zone center below the threshold. It ends when
        // the old transition width is reached, or at minimum zoom for very large zones.
        double slideProgress = 1.0;
        if (anchorProgress < 1.0)
        {
            double transitionEndZoom = OverviewZoomDefaults.ZoneCenterTransitionMinWidth * dpiX
                / Math.Max(1e-9, bounds.W);
            double slideEndZoom = Math.Max(OverviewCamera.ZoomMin,
                Math.Min(anchorZoom, transitionEndZoom));
            double slideT = Math.Clamp(
                (anchorZoom - view.Zoom) / Math.Max(1e-9, anchorZoom - slideEndZoom), 0.0, 1.0);
            slideProgress = slideT * slideT * (3.0 - 2.0 * slideT);
        }

        // Keep the layout relative to the zone rectangle and scale it with the zone,
        // so the title shrinks with the zone instead of growing with progress.
        ZoneLabelRect Relative(ZoneLabelRect r) => new(
            x + (r.X - anchorX) / Math.Max(1e-9, anchorW) * width,
            y + (r.Y - anchorY) / Math.Max(1e-9, anchorH) * height,
            r.Width / Math.Max(1e-9, anchorW) * width,
            r.Height / Math.Max(1e-9, anchorH) * height);
        var from = Relative(anchorRect);
        var to = Relative(centeredRect);
        var titleRect = new ZoneLabelRect(
            from.X + (to.X - from.X) * slideProgress,
            from.Y + (to.Y - from.Y) * slideProgress,
            from.Width + (to.Width - from.Width) * slideProgress,
            from.Height + (to.Height - from.Height) * slideProgress);
        double centerProgress = anchorProgress + (1.0 - anchorProgress) * slideProgress;
        return new ZoneLabelPresentation(titleRect, centerProgress, 1.0,
            anchorFontSize * scale, false, false, beaconDipRect) { IsTitleOnly = true };
    }
}
