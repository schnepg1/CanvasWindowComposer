using System;
using System.Windows;
using System.Windows.Media;
using static CanvasDesktop.Overlays.AgentCardDrawing;

namespace CanvasDesktop.Overlays;

internal sealed class AgentSatellitePillRenderer(Func<MissionAgentCard, AgentStatusReport?> status)
{
    public void Draw(DrawingContext dc, OverviewAnnotationContext context, MissionAgentCard card, Rect rect,
        AgentProfile agent, Color accent)
    {
        double pillRadius = Math.Min(rect.Height / 2, 12);
        dc.DrawRoundedRectangle(Surface, FrozenPen(accent, 1.5), rect, pillRadius, pillRadius);
        if (rect.Width < 20 || rect.Height < 10) return;

        dc.PushClip(new RectangleGeometry(rect, pillRadius, pillRadius));
        try
        {
            double avatarSize = Math.Min(22, Math.Max(12, rect.Height - 8));
            var avatarRect = new Rect(rect.X + 6, rect.Y + (rect.Height - avatarSize) / 2, avatarSize, avatarSize);
            DrawAvatar(dc, context, avatarRect, agent, accent, Math.Max(7, Math.Min(9, avatarSize - 4)), 1);

            var state = status(card)?.State ?? AgentExecutionState.Idle;
            var dotBrush = Frozen(TelemetryStatusPill.ColorFor(state));
            double dotRadius = Math.Min(4, Math.Max(2.5, (rect.Height - 16) / 4));
            double dotCenterX = rect.Right - 10;
            double dotCenterY = rect.Y + rect.Height / 2;
            dc.DrawEllipse(dotBrush, null, new Point(dotCenterX, dotCenterY), dotRadius, dotRadius);

            double textLeft = avatarRect.Right + 6;
            double textRight = dotCenterX - dotRadius - 6;
            if (textRight > textLeft + 8)
            {
                var title = context.Text(card.Name, Math.Max(8, Math.Min(11, rect.Height - 14)), Brushes.White);
                title.MaxTextWidth = textRight - textLeft;
                title.MaxTextHeight = Math.Max(8, rect.Height - 4);
                title.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(title, new Point(textLeft, rect.Y + (rect.Height - title.Height) / 2));
            }
        }
        finally
        {
            dc.Pop();
        }
    }
}
