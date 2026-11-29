using System;
using System.Windows;
using System.Windows.Media;

namespace CanvasDesktop;

/// <summary>Project-area painting is independent of placeholder and HUD painting.</summary>
internal sealed class ZoneAnnotationLayer : IOverviewAnnotationLayer
{
    public void Draw(DrawingContext dc, OverviewAnnotationContext context)
    {
        foreach (var zone in context.Frame.Zones)
        {
            string baseName = DisplayName(zone);
            string fullName = zone.IsMission
                ? baseName
                : baseName + (zone.IsTemporaryArea ? " · temporary windows" : "") + $" · {zone.MemberCount}";
            DrawZone(dc, zone.Bounds, baseName, fullName, (Color)ColorConverter.ConvertFromString(zone.Color), context,
                false, zone.IsTemporaryArea, context.Frame.SelectedZoneId == zone.Id, zone.IsMission, zone.MissionPositionLocked,
                zone.MemberCount > 0);
        }
        foreach (var ghost in context.Frame.Ghosts)
            DrawZone(dc, ghost, "", "", Color.FromRgb(148, 163, 184), context, true);
        if (context.Frame.Preview is { } bounds)
            DrawZone(dc, bounds, "New project area", "New project area", Color.FromRgb(96, 165, 250), context, true);
    }
    private void DrawZone(DrawingContext dc, WorldRect b, string baseName, string fullName, Color color, OverviewAnnotationContext context,
        bool preview, bool temporary = false, bool isSelected = false, bool mission = false, bool locked = false,
        bool hasMembers = false)
    {
        var rect = context.Project(b);
        var presentation = ZoneLabelLayout.GetPresentation(b, context.View);
        if (presentation is { IsMicroBeacon: true } beacon)
        {
            var beaconRect = new Rect(beacon.BeaconDipRect.X, beacon.BeaconDipRect.Y, beacon.BeaconDipRect.Width, beacon.BeaconDipRect.Height);
            if (!beaconRect.IntersectsWith(new Rect(context.Size))) return;
            var beaconBrush = new SolidColorBrush(color);
            var beaconPen = new Pen(beaconBrush, preview || mission ? 2.5 : (isSelected ? 2.5 : 2.0));
            if (preview || temporary) beaconPen.DashStyle = DashStyles.Dash;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(44, color.R, color.G, color.B)), beaconPen, beaconRect, 4, 4);
            if (hasMembers)
            {
                dc.DrawRectangle(beaconBrush, null, new Rect(beaconRect.Right - 8, beaconRect.Bottom - 8, 4, 2));
                dc.DrawRectangle(beaconBrush, null, new Rect(beaconRect.Right - 10, beaconRect.Bottom - 5, 6, 2));
            }
            return;
        }
        if (!rect.IntersectsWith(new Rect(context.Size))) return;
        var brush = new SolidColorBrush(color);
        var pen = CreateZonePen(brush, preview, temporary, isSelected, mission);
        // Only the drawing preview has a fill; saved zones don't tint app contents.
        dc.DrawRoundedRectangle(preview ? new SolidColorBrush(Color.FromArgb(22, color.R, color.G, color.B)) : null,
            pen, rect, 8, 8);
        if (fullName.Length == 0) return;
        if (!preview && isSelected && !mission)
            foreach (var handle in ZoneResizeLayout.Get(b, context.View))
                dc.DrawRoundedRectangle(brush, new Pen(Brushes.White, 1),
                    new Rect(handle.Rect.X / context.Dpi.DpiScaleX, handle.Rect.Y / context.Dpi.DpiScaleY,
                        handle.Rect.Width / context.Dpi.DpiScaleX, handle.Rect.Height / context.Dpi.DpiScaleY), 2, 2);
        if (presentation is not { TitleOpacity: > 0.01 } active) return;
        if (!preview && active.CenterProgress > 0.5) return;
        DrawTitle(dc, context, active, active.ShowMetadata ? fullName : baseName, pen, mission, locked);
    }

    public void DrawCenteredTitles(DrawingContext dc, OverviewAnnotationContext context)
    {
        foreach (var zone in context.Frame.Zones)
        {
            if (ZoneLabelLayout.GetPresentation(zone.Bounds, context.View)
                is not { IsMicroBeacon: false, TitleOpacity: > 0.01, CenterProgress: > 0.5 } title)
                continue;
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(zone.Color));
            var pen = CreateZonePen(brush, false, zone.IsTemporaryArea, context.Frame.SelectedZoneId == zone.Id, zone.IsMission);
            DrawTitle(dc, context, title, DisplayName(zone), pen, zone.IsMission, zone.MissionPositionLocked);
        }
    }

    private static Pen CreateZonePen(Brush brush, bool preview, bool temporary, bool selected, bool mission)
    {
        var pen = new Pen(brush, preview || mission ? 2.5 : selected ? 2.0 : 1.5);
        if (preview || temporary) pen.DashStyle = DashStyles.Dash;
        return pen;
    }

    private static void DrawTitle(DrawingContext dc, OverviewAnnotationContext context, ZoneLabelPresentation active,
        string name, Pen pen, bool mission, bool locked)
    {
        var header = active.Rect;
        double labelX = header.X / context.Dpi.DpiScaleX, labelY = header.Y / context.Dpi.DpiScaleY;
        var label = new Rect(labelX, labelY, header.Width / context.Dpi.DpiScaleX, header.Height / context.Dpi.DpiScaleY);
        bool centered = active.CenterProgress > 0.5;
        dc.PushOpacity(active.TitleOpacity);
        byte pillAlpha = (byte)Math.Round(255 - 85 * active.CenterProgress);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(pillAlpha, 23, 29, 41)), pen, label, 6, 6);
        double left = 10;
        if (mission && active.ShowMetadata)
        {
            if (label.Width < 78) name = locked ? "Locked" : "Mission";
            else if (!locked)
                for (int row = 0; row < 3; row++)
                    for (int column = 0; column < 2; column++)
                        dc.DrawEllipse(pen.Brush, null, new(labelX + 9 + column * 4, labelY + 10 + row * 4), 1, 1);
            string badge = locked ? "Mission · Locked" : "Mission";
            var badgeText = context.Text(badge, 11, Brushes.White);
            double badgeWidth = badgeText.Width + 12;
            if (badgeWidth + 35 < label.Width)
            {
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(61, 42, 100)), null,
                    new Rect(labelX + 21, labelY + 4, badgeWidth, 20), 4, 4);
                dc.DrawText(badgeText, new Point(labelX + 27, labelY + 6));
                left = 29 + badgeWidth;
            }
            else if (label.Width >= 78)
            {
                name = badge + " · " + name;
                left = 21;
            }
        }
        double horizontalPad = centered ? 8 : left;
        var text = context.Text(name, active.FontSize, Brushes.White);
        text.MaxTextWidth = Math.Max(1, label.Width - horizontalPad - 8);
        text.MaxTextHeight = Math.Max(16, label.Height - 6);
        text.Trimming = TextTrimming.CharacterEllipsis;
        if (centered) text.TextAlignment = TextAlignment.Center;
        double textY = centered ? labelY + Math.Max(2, (label.Height - text.Height) / 2.0) : labelY + 5;
        dc.DrawText(text, new Point(labelX + (centered ? 4 : left), textY));
        dc.Pop();
    }

    public void DrawBeaconTooltip(DrawingContext dc, OverviewAnnotationContext context)
    {
        if (context.Frame.HoveredBeaconZoneId is not { } hoveredId) return;
        foreach (var zone in context.Frame.Zones)
        {
            if (zone.Id != hoveredId) continue;
            if (ZoneLabelLayout.GetPresentation(zone.Bounds, context.View) is { IsMicroBeacon: true } beacon)
                DrawBeaconTooltip(dc, context, zone, beacon.BeaconDipRect);
            return;
        }
    }

    private static void DrawBeaconTooltip(DrawingContext dc, OverviewAnnotationContext context, ZoneView zone, ZoneLabelRect beacon)
    {
        const double inset = 4, gap = 6, padding = 10, height = 26;
        double maxWidth = Math.Min(320, context.Size.Width - 2 * inset);
        var count = context.Text($"\u00b7 {zone.MemberCount}", 13, Brushes.White);
        double nameWidth = maxWidth - count.Width - gap - 2 * padding;
        if (nameWidth < 1 || context.Size.Height < height + 2 * inset) return;

        var name = context.Text(DisplayName(zone), 13, Brushes.White);
        name.MaxTextWidth = nameWidth;
        name.MaxLineCount = 1;
        name.Trimming = TextTrimming.CharacterEllipsis;
        double width = Math.Min(name.Width, nameWidth) + gap + count.Width + 2 * padding;
        double x = Math.Clamp(Math.Round(beacon.X + (beacon.Width - width) / 2), inset, context.Size.Width - width - inset);
        double y = beacon.Y - gap - height;
        if (y < inset) y = beacon.Y + beacon.Height + gap;
        y = Math.Clamp(Math.Round(y), inset, context.Size.Height - height - inset);

        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(23, 29, 41)), new Pen(Brushes.SlateGray, 1),
            new Rect(x, y, width, height), height / 2, height / 2);
        dc.DrawText(name, new Point(x + padding, y + (height - name.Height) / 2));
        dc.DrawText(count, new Point(x + width - padding - count.Width, y + (height - count.Height) / 2));
    }

    private static string DisplayName(ZoneView zone)
    {
        const string legacyPrefix = "AI Mission Control: ";
        return zone.IsMission && zone.Name.StartsWith(legacyPrefix, StringComparison.Ordinal)
            ? zone.Name[legacyPrefix.Length..] : zone.Name;
    }
}
