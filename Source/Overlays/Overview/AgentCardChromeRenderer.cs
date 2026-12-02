using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using static CanvasDesktop.Overlays.AgentCardDrawing;

namespace CanvasDesktop.Overlays;

internal sealed class AgentCardChromeRenderer(
    Func<MissionAgentCard, AgentStatusReport?> status,
    Func<Guid, string?> stateOverride,
    Func<MissionAgentCard, string?>? resolveFolder,
    Func<Guid, bool>? isLive,
    Func<Guid, HerdrSessions.Terminal?>? getTerminal,
    Func<MissionAgentCard, ResolvedCardSkills?>? resolveSkills = null)
{
    private static readonly Brush CardRowBg = Frozen(Color.FromRgb(30, 41, 59));
    private static readonly Brush TerminalBg = Frozen(Color.FromRgb(10, 15, 29));
    private static readonly Brush TextMuted = Frozen(Color.FromRgb(148, 163, 184));
    private static readonly Brush TextFeedback = Frozen(Color.FromRgb(203, 213, 225));
    private static readonly Pen BorderSubtle = FrozenPen(Color.FromRgb(51, 65, 85), 1);
    private static readonly Brush CloseButtonBg = Frozen(Color.FromRgb(42, 18, 21));
    private static readonly Pen CloseButtonBorder = FrozenPen(Color.FromRgb(127, 29, 29), 1);
    private static readonly Pen CloseButtonGlyph = FrozenPen(Color.FromRgb(252, 165, 165), 1.4);

    private readonly Dictionary<Guid, (AgentStatusReport Report, double Width, string? State, TelemetryStatusPill Pill)> _pills = [];

    public void PruneTelemetry(IReadOnlyList<MissionAgentCard> cards)
    {
        if (_pills.Count <= cards.Count) return;
        var ids = cards.Select(card => card.Id).ToHashSet();
        foreach (var id in _pills.Keys.Where(id => !ids.Contains(id)).ToArray()) _pills.Remove(id);
    }

    public void Draw(DrawingContext dc, OverviewAnnotationContext context, MissionAgentCard card,
        AgentCardLayout layout, AgentProfile agent, Color accent, AgentRuntimeView? runtime = null, Rect? resend = null)
    {
        var rect = layout.Card;
        var border = FrozenPen(accent, 1.5);
        double radius = Math.Min(8, Math.Min(rect.Width / 2, rect.Height / 2));
        dc.DrawRoundedRectangle(Surface, border, rect, radius, radius);

        if (!layout.HasCardControls)
        {
            if (rect.Width >= 28 && rect.Height >= 14)
            {
                var mini = context.Text(card.Name, Math.Max(8, Math.Min(12, rect.Height - 6)), Brushes.White);
                mini.MaxTextWidth = rect.Width - 8;
                mini.MaxTextHeight = rect.Height - 4;
                mini.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(mini, new Point(rect.X + 4, rect.Y + 2));
            }
            return;
        }

        dc.PushClip(new RectangleGeometry(rect, 8, 8));
        try
        {
            bool live = isLive?.Invoke(card.Id) ?? false;
            DrawHeader(dc, context, card, layout, agent, accent, live);
            if (resend is { } action && runtime != null)
                DrawContextAction(dc, context, card, action, runtime);
            else if (layout.TelemetryRect is { } telemetry)
                DrawTelemetry(dc, context, card, telemetry, runtime?.Feedback);
            else
            {
                var state = status(card)?.State ?? AgentExecutionState.Idle;
                dc.DrawEllipse(Frozen(TelemetryStatusPill.ColorFor(state)), null, new Point(rect.Right - 10, rect.Bottom - 10), 3, 3);
            }
            if (layout.EnvironmentRect is { } environment)
                DrawEnvironment(dc, context, card, environment);
            if (layout.TerminalDrawerRect is { } drawer)
                DrawTerminal(dc, context, card, drawer, live);
            if (layout.ConsoleToggleRect is { } toggle)
                DrawConsoleToggle(dc, context, card, toggle, accent, border);
        }
        finally
        {
            dc.Pop();
        }
    }

    private static void DrawHeader(DrawingContext dc, OverviewAnnotationContext context, MissionAgentCard card,
        AgentCardLayout layout, AgentProfile agent, Color accent, bool live)
    {
        DrawAvatar(dc, context, layout.AvatarRect!.Value, agent, accent, 10, 1.2);

        var titleRect = layout.TitleRect!.Value;
        var title = context.Text(card.Name, 13, Brushes.White);
        title.MaxTextWidth = titleRect.Width;
        title.MaxTextHeight = titleRect.Height;
        title.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(title, titleRect.TopLeft);

        var playRect = layout.PlayStopRect!.Value;
        var playBg = live ? Frozen(Color.FromRgb(127, 29, 29)) : Frozen(Color.FromRgb(6, 78, 59));
        var playBorder = live ? FrozenPen(Color.FromRgb(239, 68, 68), 1) : FrozenPen(Color.FromRgb(16, 185, 129), 1);
        dc.DrawRoundedRectangle(playBg, playBorder, playRect, 4, 4);
        var playText = context.Text(live ? "■ Stop" : "▶ Start", 10, Brushes.White);
        playText.MaxTextWidth = playRect.Width;
        DrawCenteredText(dc, playText, playRect);

        var close = layout.CloseRect!.Value;
        dc.DrawRoundedRectangle(CloseButtonBg, CloseButtonBorder, close, 4, 4);
        const double inset = 5;
        dc.DrawLine(CloseButtonGlyph,
            new Point(close.X + inset, close.Y + inset),
            new Point(close.Right - inset, close.Bottom - inset));
        dc.DrawLine(CloseButtonGlyph,
            new Point(close.Right - inset, close.Y + inset),
            new Point(close.X + inset, close.Bottom - inset));
    }

    private void DrawContextAction(DrawingContext dc, OverviewAnnotationContext context, MissionAgentCard card,
        Rect rect, AgentRuntimeView runtime)
    {
        dc.DrawRoundedRectangle(CardRowBg, BorderSubtle, rect, 6, 6);
        var state = status(card)?.State ?? AgentExecutionState.Idle;
        dc.DrawEllipse(Frozen(TelemetryStatusPill.ColorFor(state)), null, new Point(rect.X + 10, rect.Y + 12), 3, 3);
        var text = context.Text(runtime.ActionLabel, 11,
            runtime.Action == AgentContextAction.Pending ? Brushes.White : TextMuted);
        text.MaxTextWidth = rect.Width - 24;
        text.MaxLineCount = 1;
        text.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(text, new Point(rect.X + 19, rect.Y + (rect.Height - text.Height) / 2));
    }

    private void DrawTelemetry(DrawingContext dc, OverviewAnnotationContext context, MissionAgentCard card, Rect rect, string? feedback)
    {
        var reported = status(card);
        var report = reported ?? new(card.Role, AgentExecutionState.Idle);
        var state = feedback ?? stateOverride(card.Id) ?? (reported == null ? "No status reported" : null);
        try
        {
            // Bucket the badge's layout width so smooth zoom does not rebuild its WPF template every frame.
            double badgeWidth = rect.Width >= AgentCardLayout.MaximumTelemetryWidth
                ? AgentCardLayout.MaximumTelemetryWidth
                : Math.Floor(rect.Width / 16) * 16;
            if (!_pills.TryGetValue(card.Id, out var cached) || cached.Report.State != report.State
                || cached.Report.Detail != report.Detail || cached.Width != badgeWidth || cached.State != state)
            {
                var pill = new TelemetryStatusPill(report, badgeWidth, state);
                pill.Brush.Stretch = Stretch.UniformToFill;
                _pills[card.Id] = cached = (report, badgeWidth, state, pill);
            }
            dc.DrawRectangle(cached.Pill.Brush, null, rect);
        }
        catch
        {
            dc.DrawRoundedRectangle(CardRowBg, BorderSubtle, rect, 4, 4);
            var fallback = context.Text("● " + (state ?? report.State.ToString()), 10, Brushes.White);
            fallback.MaxTextWidth = rect.Width - 12;
            fallback.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(fallback, new Point(rect.X + 6, rect.Y + 4));
        }
    }

    private void DrawEnvironment(DrawingContext dc, OverviewAnnotationContext context, MissionAgentCard card, Rect rect)
    {
        string? folder = resolveFolder?.Invoke(card) ?? card.WorkingFolder;
        var resolved = resolveSkills?.Invoke(card);
        var skillsSlot = card.Layout.AgentPlugs?.Slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);
        bool ignoreProject = resolved?.IgnoreProjectSkills == true || skillsSlot?.IgnoreProjectSkills == true;
        bool ignoreTeam = resolved?.IgnoreTeamSkills == true || skillsSlot?.IgnoreTeamSkills == true;

        dc.DrawRoundedRectangle(CardRowBg, BorderSubtle, rect, 4, 4);
        double badgesWidth = (ignoreProject ? 54 : 0) + (ignoreTeam ? 58 : 0);
        var label = context.Text(GitWorktreeHelper.FormatEnvironmentLabel(folder), 10, TextFeedback);
        label.MaxTextWidth = Math.Max(20, rect.Width - 10 - badgesWidth);
        label.MaxTextHeight = 18;
        label.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(label, new Point(rect.X + 6, rect.Y + 3));

        if (ignoreProject || ignoreTeam)
            AgentPlugNodeRenderer.DrawOptOutBadges(dc, context, ignoreProject, ignoreTeam,
                rightX: rect.Right - 4, topY: rect.Y + 2, height: 18);
    }

    private void DrawTerminal(DrawingContext dc, OverviewAnnotationContext context, MissionAgentCard card,
        Rect rect, bool live)
    {
        dc.DrawRoundedRectangle(TerminalBg, BorderSubtle, rect, 4, 4);
        dc.PushClip(new RectangleGeometry(rect, 4, 4));
        try
        {
            var terminal = getTerminal?.Invoke(card.Id);
            string sessionLine = terminal is { IsLive: true }
                ? $"Address: {terminal.Address}  State: {terminal.AgentState ?? terminal.State}"
                : "[Console offline. Click ▶ Start or use right-click menu to run]";

            DrawLine(">_ Live Terminal Console", 10, TextMuted, 6);
            DrawLine(sessionLine, 9, live ? Frozen(Color.FromRgb(167, 243, 208)) : TextMuted, 24);
            if (rect.Height >= 54 && !string.IsNullOrWhiteSpace(card.Prompt))
                DrawLine($"Prompt: {card.Prompt}", 9, TextMuted, 40);
        }
        finally
        {
            dc.Pop();
        }

        void DrawLine(string value, double fontSize, Brush brush, double y)
        {
            var line = context.Text(value, fontSize, brush);
            line.MaxTextWidth = rect.Width - 16;
            line.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(line, new Point(rect.X + 8, rect.Y + y));
        }
    }

    private static void DrawConsoleToggle(DrawingContext dc, OverviewAnnotationContext context, MissionAgentCard card,
        Rect rect, Color accent, Pen border)
    {
        bool open = card.Bounds.Height >= 180;
        dc.DrawRoundedRectangle(open ? Frozen(Color.FromArgb(40, accent.R, accent.G, accent.B)) : CardRowBg,
            open ? border : BorderSubtle, rect, 5, 5);
        var text = context.Text(open ? "▲  Fold terminal" : "▼  Open terminal", 10, open ? Brushes.White : TextFeedback);
        DrawCenteredText(dc, text, rect);
    }
}

internal static class AgentCardDrawing
{
    public static readonly Brush Surface = Frozen(Color.FromRgb(15, 23, 42));

    public static void DrawAvatar(DrawingContext dc, OverviewAnnotationContext context, Rect rect, AgentProfile agent,
        Color accent, double fontSize, double borderWidth)
    {
        var background = Frozen(Color.FromArgb(45, accent.R, accent.G, accent.B));
        double radius = rect.Width / 2;
        dc.DrawRoundedRectangle(background, FrozenPen(accent, borderWidth), rect, radius, radius);
        string initial = agent.Id switch
        {
            "codex" => "C",
            "claude" => "CC",
            "gemini" => "G",
            "aider" => "A",
            "opencode" => "O",
            _ => agent.DisplayName.Length > 0 ? agent.DisplayName.Substring(0, 1) : "A"
        };
        DrawCenteredText(dc, context.Text(initial, fontSize, Brushes.White), rect);
    }

    public static void DrawCenteredText(DrawingContext dc, FormattedText text, Rect rect)
    {
        text.Trimming = TextTrimming.None;
        dc.DrawText(text, new Point(rect.X + (rect.Width - text.Width) / 2, rect.Y + (rect.Height - text.Height) / 2));
    }

    public static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static Pen FrozenPen(Color color, double thickness)
    {
        var pen = new Pen(Frozen(color), thickness);
        pen.Freeze();
        return pen;
    }
}
