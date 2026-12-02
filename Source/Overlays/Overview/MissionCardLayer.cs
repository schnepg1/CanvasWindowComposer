using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed record MissionAgentCard(CanvasAnnotation Layout)
{
    public Guid Id => Layout.Id;
    public string TaskId => Layout.AgentTaskId;
    public string Role => Layout.AgentRole;
    public string Name => Layout.AgentName ??
        (string.IsNullOrWhiteSpace(Layout.Text) ? Role : Layout.Text.Split('\n')[0].Trim());
    public CanvasRect Bounds => Layout.Bounds;
    public string? Prompt => Layout.AgentPrompt;
    public string? WorkingFolder => Layout.AgentWorkingFolder;

    public static bool IsCard(CanvasAnnotation item) => item.IsAgentCard();
}

internal sealed class MissionCardLayer(
    Func<IEnumerable<MissionAgentCard>> cards,
    Func<MissionAgentCard, AgentStatusReport?> status,
    Func<Guid, string?> stateOverride,
    Func<MissionAgentCard, string?>? resolveFolder = null,
    Func<Guid, bool>? isLive = null,
    Func<Guid, HerdrSessions.Terminal?>? getTerminal = null,
    Func<string?, AgentProfile>? findProfile = null,
    Func<MissionAgentCard, long, AgentPlugAnimationSample>? samplePlugs = null,
    Func<bool>? hasAnimatedPlugs = null,
    Func<MissionAgentCard, ResolvedCardSkills?>? resolveSkills = null) : IOverviewAnnotationLayer
{
    private readonly AgentCardChromeRenderer _chrome = new(status, stateOverride, resolveFolder, isLive, getTerminal, resolveSkills);
    private readonly AgentSatellitePillRenderer _satellite = new(status);

    public bool HasAnimatedContent => hasAnimatedPlugs?.Invoke() == true;

    public void Draw(DrawingContext dc, OverviewAnnotationContext context)
    {
        var items = cards().ToArray();
        var runtime = context.Frame.AgentRuntime;
        _chrome.PruneTelemetry(items);
        AgentContextRadiusOverlay.DrawPassive(dc, context);
        var viewport = new Rect(context.Size);
        var visibleCables = context.Frame.AgentCables.Where(pose => AgentCableRenderer.MeetsLod(context.View, pose.CardBounds)
            && AgentCableRenderer.ControlBounds(pose, context.View).IntersectsWith(viewport)).ToArray();
        foreach (var pose in visibleCables)
            AgentCableRenderer.Draw(dc, context, pose);
        foreach (var pose in visibleCables)
        {
            if (!AgentPlugNodeLayout.TryProject(pose, context.View, viewport, out var node)) continue;
            context.Frame.DockedNotes.TryGetValue(pose.Key, out var note);
            var card = pose.Key.Kind == AgentPlugKind.Skills
                ? items.FirstOrDefault(item => item.Id == pose.Key.CardId)
                : null;
            var skillsSlot = card?.Layout.AgentPlugs?.Slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);
            var resolvedSkills = card != null ? resolveSkills?.Invoke(card) : null;
            AgentPlugNodeRenderer.Draw(dc, context, pose.Key.Kind, node.Anchor, pose.Trim, note,
                note != null && context.Frame.EditingDockedNote == note.Id,
                context.Frame.AgentTrayHighlight == pose.Key,
                context.Frame.AgentContextHover is { } hover && hover.Key == pose.Key ? hover.Header : null,
                runtime?.Cards.GetValueOrDefault(pose.Key.CardId)?.Brain, node.Scale, skillsSlot, resolvedSkills, node.Connection);
        }

        (Rect Anchor, string Label)? tooltip = null;
        foreach (var card in items)
        {
            var world = context.Frame.VisualAgentCardBounds.TryGetValue(card.Id, out var moved) ? moved : card.Bounds;
            var bounds = context.View.WorldToDip(world);
            if (!AgentCardLayout.IsVisible(bounds)) continue;

            var layout = AgentCardLayout.FromDip(bounds);
            bool compact = AgentCardLayout.IsCompact(card.Bounds);
            var gear = compact ? null : layout.PlugGearRect;
            bool expanded = card.Layout.AgentPlugs?.Expanded == true;
            var sample = gear != null && !context.ReduceMotion && !context.MotionActive && samplePlugs != null
                ? samplePlugs(card, context.Timestamp) : AgentPlugAnimationSample.Settled(expanded);
            var visualBounds = gear is { } badge ? layout.PlugVisualBounds(badge, sample) : layout.Card;
            if (!visualBounds.IntersectsWith(viewport)) continue;

            var agent = findProfile?.Invoke(card.Role) ?? HerdrSessions.FindAgent(card.Role);
            var accent = (Color)ColorConverter.ConvertFromString(agent.AccentColorHex);
            var model = runtime?.Cards.GetValueOrDefault(card.Id);
            Rect? resend = runtime != null && runtime.ResendRects.TryGetValue(card.Id, out var action) ? action : null;
            if (layout.Card.IntersectsWith(viewport))
            {
                if (compact) _satellite.Draw(dc, context, card, layout.Card, agent, accent);
                else _chrome.Draw(dc, context, card, layout, agent, accent, model, resend);
            }
            if (resend is { } actionRect && model != null && runtime?.HoveredResend == card.Id)
                tooltip = (actionRect, model.Feedback is { } feedback ? $"{model.ActionLabel}\n{feedback}" : model.ActionLabel);
            if (gear is not { } gearRect) continue;

            AgentPlugRenderer.Draw(dc, layout, gearRect, sample);
            if (context.Frame.AgentPlugHover is not { } hover || hover.CardId != card.Id) continue;
            if (hover.IsGear)
            {
                var label = expanded ? "Hide plugs" : "Show plugs";
                var summary = model?.PlugSummary;
                var resolved = resolveSkills?.Invoke(card);
                var slot = card.Layout.AgentPlugs?.Slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);
                string? skillsLine = FormatSkillsPlugSummary(resolved, slot);
                if (skillsLine != null)
                    summary = summary == null ? skillsLine : $"{summary}\n{skillsLine}";
                tooltip = (gearRect, summary == null ? label : $"{label}\n{summary}");
            }
            else if (!sample.IsAnimating && hover.Socket is { } kind && sample.Socket(kind) > 0)
            {
                var socket = AgentCardLayout.PlugSockets[(int)kind];
                tooltip = (layout.SocketRect(socket, sample.Socket(kind)), socket.Label);
            }
        }
        if (tooltip is { } hint) AgentPlugRenderer.DrawTooltip(dc, context, hint.Anchor, hint.Label);
    }

    internal static string? FormatSkillsPlugSummary(ResolvedCardSkills? resolved, AgentPlugSlotState? slot)
    {
        bool ignoreProject = resolved?.IgnoreProjectSkills == true || slot?.IgnoreProjectSkills == true;
        bool ignoreTeam = resolved?.IgnoreTeamSkills == true || slot?.IgnoreTeamSkills == true;
        int count = resolved != null
            ? resolved.ActiveSkills.Count
            : slot?.SelectedSkillIds is { IsDefaultOrEmpty: false } ids ? ids.Length : 0;
        if (count == 0 && !ignoreProject && !ignoreTeam)
            return null;

        var badges = new List<string>(2);
        if (ignoreProject) badges.Add("No Proj");
        if (ignoreTeam) badges.Add("No Team");
        string suffix = badges.Count > 0 ? $" [{string.Join(", ", badges)}]" : "";
        return $"Skills · {(count == 0 ? "Empty" : $"{count} active")}{suffix}";
    }
}
