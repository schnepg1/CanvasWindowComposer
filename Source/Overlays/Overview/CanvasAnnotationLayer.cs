using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace CanvasDesktop.Overlays;

using CanvasDesktop.CanvasView;

internal sealed class CanvasAnnotationLayer(AnnotationDocument document, AnnotationCanvasTool tool, Func<Guid> desktop, Func<bool> visible, Func<Guid, bool>? hidden = null, Func<IReadOnlyList<CanvasRect>>? windowOccluders = null, Func<CanvasAnnotation?>? connectionPreview = null, Func<CanvasAnnotation, AgentStatusReport?>? telemetryState = null) : IOverviewAnnotationLayer
{
    public bool HasAnimatedContent => visible() && document.Items.Any(item => item.DesktopId == desktop()
        && item.Kind != AnnotationKind.Arrow && !item.InBackground && !MissionAgentCard.IsCard(item)
        && !document.IsHiddenByPlugDocking(item)
        && telemetryState?.Invoke(item) is { State: not AgentExecutionState.Idle });
    private readonly Dictionary<Guid, (AgentExecutionState State, string Detail, double Width, TelemetryStatusPill Pill)> _pills = [];
    private readonly Dictionary<(Guid Id, AnnotationTextDetail Detail), (CanvasAnnotation Item, double Dpi, DrawingGroup Drawing)> _artwork = [];
    private readonly Dictionary<string, (SolidColorBrush AccentBrush, SolidColorBrush TintedBrush, Pen CrispPen)> _chromeCache = [];
    private long _revision = -1;

    internal enum AnnotationLodLevel
    {
        Full,
        HeadingsOnly,
        Simplified,
        Micro
    }

    internal static AnnotationLodLevel GetLodLevel(CanvasAnnotation item, double dipScale, Rect projectedRect)
    {
        if (item.Kind == AnnotationKind.Arrow)
        {
            return item.FontSize * dipScale >= OverviewZoomDefaults.AnnotationTextMinProjectedFontSize
                ? AnnotationLodLevel.Full
                : AnnotationLodLevel.Simplified;
        }

        if (Math.Max(projectedRect.Width, projectedRect.Height) < OverviewZoomDefaults.AnnotationMicroCardMinProjectedSize)
        {
            return AnnotationLodLevel.Micro;
        }

        if (item.Kind == AnnotationKind.Text && item.Text.Contains('\n'))
        {
            double projectedFontSize = item.FontSize * dipScale;
            return projectedFontSize >= 6.5 ? AnnotationLodLevel.Full
                : projectedFontSize >= 4.0 ? AnnotationLodLevel.HeadingsOnly
                : AnnotationLodLevel.Simplified;
        }

        return item.FontSize * dipScale >= OverviewZoomDefaults.AnnotationTextMinProjectedFontSize
            ? AnnotationLodLevel.Full
            : AnnotationLodLevel.Simplified;
    }

    private DrawingGroup Artwork(CanvasAnnotation item, double dpi, AnnotationTextDetail detail, bool transient)
    {
        var key = (item.Id, detail);
        if (!transient && _artwork.TryGetValue(key, out var cached) && cached.Item == item && cached.Dpi == dpi)
            return cached.Drawing;
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open()) AnnotationVisual.Draw(dc, item, dpi, textDetail: detail);
        drawing.Freeze();
        if (!transient) _artwork[key] = (item, dpi, drawing);
        return drawing;
    }

    public void Draw(DrawingContext dc, OverviewAnnotationContext context)
    {
        if (!visible() || OverviewZoomDefaults.IsTitleOnlyZoom(context.View.Zoom)) return;
        // Camera movement only changes transforms; keep expensive text layout out of that path.
        if (_revision != document.Revision) { _artwork.Clear(); _pills.Clear(); _revision=document.Revision; }
        var preview = tool.Preview;
        var conn = connectionPreview?.Invoke();
        double dipScaleX = context.View.Zoom / context.Dpi.DpiScaleX;
        double dipScaleY = context.View.Zoom / context.Dpi.DpiScaleY;
        double strokeScale = Math.Min(dipScaleX, dipScaleY);
        var items = document.Items.Where(a => a.DesktopId == desktop() && !a.InInventory && a.Id != preview?.Id
            && !MissionAgentCard.IsCard(a) && hidden?.Invoke(a.Id) != true && !document.IsHiddenByPlugDocking(a)).ToList();
        if (preview != null && preview.DesktopId == desktop() && !document.IsHiddenByPlugDocking(preview)) items.Add(preview);
        if (conn != null && conn.DesktopId == desktop() && !document.IsHiddenByPlugDocking(conn)) items.Add(conn);
        foreach (var item in items)
        {
            if (item.Kind == AnnotationKind.Arrow)
            {
                if ((item.SourceId is { } sid && document.Items.Any(a => a.Id == sid && a.InInventory))
                    || (item.TargetId is { } tid && document.Items.Any(a => a.Id == tid && a.InInventory)))
                    continue;
                if (context.Frame.Zones.Any(z => Contains(z.Bounds, item.A) && Contains(z.Bounds, item.B)
                    && ZoneLabelLayout.GetPresentation(z.Bounds, context.View) is { HidesContents: true }))
                    continue;
            }
            var projected = context.View.WorldToDip(item.Bounds);
            var rect = new Rect(projected.X,projected.Y,projected.Width,projected.Height);
            if (!new Rect(-32,-32,context.Size.Width+64,context.Size.Height+64).IntersectsWith(rect)) continue;
            bool pushedClip = false;
            if (item.InBackground && windowOccluders?.Invoke() is { } occluders)
            {
                List<Rect>? intersecting = null;
                foreach (var w in occluders)
                {
                    if (CanvasSelection.Intersects(item.Bounds, w))
                    {
                        var wDip = context.View.WorldToDip(w);
                        var wRect = new Rect(wDip.X, wDip.Y, Math.Max(0, wDip.Width), Math.Max(0, wDip.Height));
                        if (wRect.IntersectsWith(rect))
                        {
                            intersecting ??= new();
                            intersecting.Add(wRect);
                        }
                    }
                }
                if (intersecting != null && intersecting.Count > 0)
                {
                    Geometry clip = new RectangleGeometry(rect);
                    foreach (var wRect in intersecting)
                    {
                        clip = new CombinedGeometry(GeometryCombineMode.Exclude, clip, new RectangleGeometry(wRect));
                    }
                    dc.PushClip(clip);
                    pushedClip = true;
                }
            }

            var lod = GetLodLevel(item, dipScaleY, rect);
            bool useMinimumStroke = item.Stroke * strokeScale < OverviewZoomDefaults.AnnotationMinBorderScreenThickness;
            if (item.Kind != AnnotationKind.Arrow && (lod == AnnotationLodLevel.Full || lod == AnnotationLodLevel.HeadingsOnly))
            {
                var center = new CanvasPoint(item.Bounds.X + item.Bounds.Width / 2, item.Bounds.Y + item.Bounds.Height / 2);
                if (context.Frame.Zones.Any(z => Contains(z.Bounds, center)
                    && ZoneLabelLayout.GetPresentation(z.Bounds, context.View) is { } presentation
                    && (presentation.IsMicroBeacon || (presentation.CenterProgress > 0.5 && presentation.TitleOpacity > 0.1))))
                    lod = AnnotationLodLevel.Simplified;
            }
            var report = item.Kind != AnnotationKind.Arrow && !item.InBackground ? telemetryState?.Invoke(item) : null;
            if (item.Kind == AnnotationKind.Arrow && useMinimumStroke)
            {
                DrawCrispArrow(dc, item, context.View);
                if (lod == AnnotationLodLevel.Full && !string.IsNullOrWhiteSpace(item.Text))
                {
                    dc.PushTransform(new TranslateTransform(rect.X, rect.Y));
                    dc.PushTransform(new ScaleTransform(dipScaleX, dipScaleY));
                    AnnotationVisual.DrawArrowLabel(dc, item, context.Dpi.PixelsPerDip, GetChromeResources(item.Color).AccentBrush);
                    dc.Pop();
                    dc.Pop();
                }
            }
            else if (lod == AnnotationLodLevel.Micro)
            {
                DrawMicroCard(dc, item, rect);
            }
            else
            {
                // Scale the whole artwork together, including type, inset, stroke and arrowheads.
                dc.PushTransform(new TranslateTransform(rect.X, rect.Y));
                dc.PushTransform(new ScaleTransform(dipScaleX, dipScaleY));
                var detail = lod switch
                {
                    AnnotationLodLevel.Full => AnnotationTextDetail.Full,
                    AnnotationLodLevel.HeadingsOnly => AnnotationTextDetail.HeadingsOnly,
                    _ => AnnotationTextDetail.None
                };
                dc.DrawDrawing(Artwork(item, context.Dpi.PixelsPerDip, detail, item.Id == preview?.Id));
                if (report != null && (report.State != AgentExecutionState.Idle || item.AgentRole.Length > 0)
                    && item.Bounds.Width >= 80 && rect.Width >= OverviewZoomDefaults.DistantLodProjectedSizeThreshold)
                {
                    double width = item.Bounds.Width - 16;
                    if (!_pills.TryGetValue(item.Id, out var cached) || cached.State != report.State || cached.Detail != report.Detail || cached.Width != width)
                        _pills[item.Id] = cached = (report.State, report.Detail, width, new TelemetryStatusPill(report, width));
                    dc.DrawRectangle(cached.Pill.Brush, null, new Rect(8, item.AgentRole.Length > 0 ? 8 : -32, width, 28));
                }
                dc.Pop(); dc.Pop();

                if (item.Kind != AnnotationKind.Arrow && useMinimumStroke)
                {
                    DrawCrispBorder(dc, item, rect, dipScaleX);
                }
            }
            if (pushedClip) dc.Pop();

            // Telemetry Glow HUD
            if (report is { State: not AgentExecutionState.Idle })
            {
                DrawTelemetryGlow(dc, rect, report.State, context);
            }

            if (tool.Mode == AnnotationMode.Select && item.Id == tool.SelectedId)
            {
                dc.DrawRectangle(null,new Pen(Brushes.DeepSkyBlue,2),rect);
                double half = AnnotationGeometry.HandleSize/2;
                foreach (var handle in AnnotationGeometry.ShowHandles(item, context.View) ? AnnotationGeometry.Handles(item) : [])
                {
                    var p = context.View.LocalToDip(context.View.WorldToLocal(handle));
                    dc.DrawRoundedRectangle(Brushes.White,new Pen(Brushes.DodgerBlue,2),new Rect(p.X-half,p.Y-half,half*2,half*2),2,2);
                }
            }
        }
    }

    private static bool Contains(WorldRect bounds, CanvasPoint point)
        => point.X >= bounds.X && point.X <= bounds.X + bounds.W
            && point.Y >= bounds.Y && point.Y <= bounds.Y + bounds.H;

    private void DrawCrispArrow(DrawingContext dc, CanvasAnnotation item, CanvasViewTransform view)
    {
        Point Project(CanvasPoint point)
        {
            var dip = view.LocalToDip(view.WorldToLocal(point));
            return new Point(dip.X, dip.Y);
        }

        var a = Project(item.A);
        var b = Project(item.B);
        var chrome = GetChromeResources(item.Color);
        Point c1 = a, c2 = b;
        if (item.Routing == ConnectorRouting.Curved)
        {
            var controls = AnnotationGeometry.BezierControlPoints(item.A, item.SourcePort, item.B, item.TargetPort);
            c1 = Project(controls.C1);
            c2 = Project(controls.C2);
        }
        var direction = item.Routing == ConnectorRouting.Curved ? b - c2 : b - a;
        if (direction.Length < 0.0001) direction = b - a;
        if (direction.Length < 0.0001) direction = new Vector(1, 0);
        direction.Normalize();

        // Keep the head legible along with the floored stroke at distant zoom levels.
        double headLength = Math.Max(4, Math.Max(20.0, item.Stroke * 3.2) * view.Zoom);
        double headWidth = Math.Max(2, Math.Max(10.0, item.Stroke * 1.8) * view.Zoom);
        var shaftEnd = b - direction * (headLength - 0.5);
        if (item.Routing == ConnectorRouting.Curved)
        {
            var geometry = new StreamGeometry();
            using (var path = geometry.Open())
            {
                path.BeginFigure(a, false, false);
                path.BezierTo(c1, c2, shaftEnd, true, false);
            }
            geometry.Freeze();
            dc.DrawGeometry(null, chrome.CrispPen, geometry);
        }
        else dc.DrawLine(chrome.CrispPen, a, shaftEnd);

        var normal = new Vector(-direction.Y, direction.X);
        var basePoint = b - direction * headLength;
        var head = new StreamGeometry();
        using (var path = head.Open())
        {
            path.BeginFigure(b, true, true);
            path.LineTo(basePoint + normal * headWidth, true, false);
            path.LineTo(basePoint - normal * headWidth, true, false);
        }
        head.Freeze();
        dc.DrawGeometry(chrome.AccentBrush, null, head);
    }

    private (SolidColorBrush AccentBrush, SolidColorBrush TintedBrush, Pen CrispPen) GetChromeResources(string colorHex)
    {
        if (_chromeCache.TryGetValue(colorHex, out var cached)) return cached;
        var color = (Color)ColorConverter.ConvertFromString(colorHex);
        var accent = new SolidColorBrush(color);
        accent.Freeze();
        var tinted = new SolidColorBrush(Color.FromArgb(42, color.R, color.G, color.B));
        tinted.Freeze();
        var pen = new Pen(accent, OverviewZoomDefaults.AnnotationMinBorderScreenThickness);
        pen.Freeze();
        cached = (accent, tinted, pen);
        _chromeCache[colorHex] = cached;
        return cached;
    }

    private void DrawMicroCard(DrawingContext dc, CanvasAnnotation item, Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var chrome = GetChromeResources(item.Color);
        Brush fill = item.CardFill switch
        {
            AnnotationCardFill.None => chrome.AccentBrush,
            AnnotationCardFill.Tinted => chrome.TintedBrush,
            _ => AnnotationVisual.CardBackground
        };
        if (item.Kind == AnnotationKind.Ellipse)
        {
            dc.DrawEllipse(fill, null, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), rect.Width / 2, rect.Height / 2);
        }
        else
        {
            dc.DrawRectangle(fill, null, rect);
        }
    }

    private void DrawCrispBorder(DrawingContext dc, CanvasAnnotation item, Rect rect, double scale)
    {
        if (rect.Width < OverviewZoomDefaults.AnnotationMinBorderScreenThickness * 2
            || rect.Height < OverviewZoomDefaults.AnnotationMinBorderScreenThickness * 2)
        {
            return;
        }
        var pen = GetChromeResources(item.Color).CrispPen;
        if (item.Kind == AnnotationKind.Rectangle)
        {
            dc.DrawRectangle(null, pen, rect);
        }
        else if (item.Kind == AnnotationKind.Ellipse)
        {
            dc.DrawEllipse(null, pen, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), rect.Width / 2, rect.Height / 2);
        }
        else
        {
            double radius = Math.Min(6.0 * scale, Math.Min(rect.Width, rect.Height) / 2.0);
            dc.DrawRoundedRectangle(null, pen, rect, radius, radius);
        }
    }

    private static void DrawTelemetryGlow(DrawingContext dc, Rect rect, AgentExecutionState state, OverviewAnnotationContext context)
    {
        Color glowColor = state switch
        {
            AgentExecutionState.Working => Color.FromRgb(56, 189, 248),   // Cyan / Blue (#38BDF8)
            AgentExecutionState.Testing => Color.FromRgb(245, 158, 11),   // Amber (#F59E0B)
            AgentExecutionState.Blocked => Color.FromRgb(251, 146, 60),   // Orange (#FB923C)
            AgentExecutionState.Done => Color.FromRgb(16, 185, 129),      // Emerald Green (#10B981)
            AgentExecutionState.Error => Color.FromRgb(239, 68, 68),      // Red (#EF4444)
            _ => Colors.Transparent
        };

        if (glowColor == Colors.Transparent) return;

        double pulse = context.ReduceMotion || context.MotionActive ? 0.7 : 0.7 + 0.3 * Math.Sin(context.Timestamp / 220.0);

        byte outerAlpha = (byte)(35 * pulse);
        byte midAlpha = (byte)(80 * pulse);
        byte innerAlpha = (byte)(180 * pulse);

        var outerPen = new Pen(new SolidColorBrush(Color.FromArgb(outerAlpha, glowColor.R, glowColor.G, glowColor.B)), 8) { LineJoin = PenLineJoin.Round };
        var midPen = new Pen(new SolidColorBrush(Color.FromArgb(midAlpha, glowColor.R, glowColor.G, glowColor.B)), 4) { LineJoin = PenLineJoin.Round };
        var innerPen = new Pen(new SolidColorBrush(Color.FromArgb(innerAlpha, glowColor.R, glowColor.G, glowColor.B)), 1.5) { LineJoin = PenLineJoin.Round };
        outerPen.Freeze(); midPen.Freeze(); innerPen.Freeze();

        dc.DrawRoundedRectangle(null, outerPen, new Rect(rect.X - 3, rect.Y - 3, rect.Width + 6, rect.Height + 6), 8, 8);
        dc.DrawRoundedRectangle(null, midPen, new Rect(rect.X - 1.5, rect.Y - 1.5, rect.Width + 3, rect.Height + 3), 7, 7);
        dc.DrawRoundedRectangle(null, innerPen, rect, 6, 6);

    }
}
