using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

internal sealed record MissionAgentCard(CanvasAnnotation Layout)
{
    public Guid Id => Layout.Id;
    public string TaskId => Layout.AgentTaskId;
    public string Role => Layout.AgentRole;
    public string Name => string.IsNullOrWhiteSpace(Layout.Text) ? Role : Layout.Text.Split('\n')[0].Trim();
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
    Func<string?, AgentProfile>? findProfile = null) : IOverviewAnnotationLayer
{
    private readonly AgentCardChromeRenderer _chrome = new(status, stateOverride, resolveFolder, isLive, getTerminal);
    private readonly AgentSatellitePillRenderer _satellite = new(status);

    public bool HasAnimatedContent => false;

    public void Draw(DrawingContext dc, OverviewAnnotationContext context)
    {
        var items = cards().ToArray();
        _chrome.PruneTelemetry(items);
        var viewport = new Rect(context.Size);
        foreach (var card in items)
        {
            var bounds = context.View.WorldToDip(card.Bounds);
            if (!AgentCardLayout.IsVisible(bounds)) continue;

            var layout = AgentCardLayout.FromDip(bounds);
            if (!layout.Card.IntersectsWith(viewport)) continue;

            var agent = findProfile?.Invoke(card.Role) ?? HerdrSessions.FindAgent(card.Role);
            var accent = (Color)ColorConverter.ConvertFromString(agent.AccentColorHex);
            if (AgentCardLayout.IsCompact(card.Bounds))
                _satellite.Draw(dc, context, card, layout.Card, agent, accent);
            else
                _chrome.Draw(dc, context, card, layout, agent, accent);
        }
    }
}
