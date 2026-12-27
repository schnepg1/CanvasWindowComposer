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
        {
            // Below the title-only threshold the zone shows only its centered title.
            // Freeze the title layout at the threshold and scale it with the zone
            // rectangle so the full title stays together while zooming out.
            double anchorZoom = OverviewZoomDefaults.ZoneTitleOnlyZoom;
            double inverseScale = anchorZoom / view.Zoom;
            double scale = view.Zoom / anchorZoom;
            double anchorW = width * inverseScale;
            double anchorH = height * inverseScale;
            double anchorPillW = Math.Max(24.0 * dpiX,
                anchorW * OverviewZoomDefaults.ZoneCenteredTitleWidthFraction);
            double anchorPillH = Math.Clamp(anchorH * 0.45, 24.0 * dpiY, 36.0 * dpiY);
            double pillW = anchorPillW * scale;
            double pillH = anchorPillH * scale;
            double pillX = x + (width - pillW) / 2.0;
            double pillY = y + (height - pillH) / 2.0;
            double titleFontSize = OverviewZoomDefaults.ZoneCenteredTitleBaseFontSize * scale;
            return new ZoneLabelPresentation(new ZoneLabelRect(pillX, pillY, pillW, pillH),
                1.0, 1.0, titleFontSize, false, false, beaconDipRect) { IsTitleOnly = true };
        }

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
}
