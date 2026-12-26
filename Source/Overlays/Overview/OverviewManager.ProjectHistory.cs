using System;
using System.IO;
using System.Linq;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    internal static bool MatchesHistoryOwner(CanvasAnnotation original, CanvasAnnotation? current,
        string folder, string? resolvedFolder)
    {
        if (current == null || current.Id != original.Id || current.DesktopId != original.DesktopId ||
            current.AgentRole != original.AgentRole || current.InInventory || !MissionAgentCard.IsCard(current) ||
            !Path.IsPathFullyQualified(folder) || !Path.IsPathFullyQualified(resolvedFolder ?? "")) return false;
        try
        {
            return string.Equals(AgentConversationStore.Normalize(folder), AgentConversationStore.Normalize(resolvedFolder!),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { return false; }
    }

    private void ShowProjectHistory(CanvasAnnotation source, string folder)
    {
        var document = _annotationDocument;
        var desktop = _annotationDesktop();
        if (document == null) return;
        var owners = RuntimeCards().Where(card => AgentConversationStore.Supports(HerdrSessions.FindAgent(card.AgentRole).Id) &&
            MatchesHistoryOwner(card, card, folder, ResolveCardFolder(new(card)))).ToDictionary(card => card.Id);
        if (!owners.TryGetValue(source.Id, out var owner) || owner.AgentRole != source.AgentRole ||
            source.DesktopId != desktop) return;
        var cards = owners.Values.Select(card => new HistoryCard(card.Id, new MissionAgentCard(card).Name,
            HerdrSessions.FindAgent(card.AgentRole).Id)).ToArray();

        string? CheckOwner(HistoryEntry entry)
        {
            if (_disposed || document != _annotationDocument || desktop != _annotationDesktop() ||
                !owners.TryGetValue(entry.Card.CardId, out var original) || HerdrSessions.FindAgent(original.AgentRole).Id != entry.Card.ProfileId ||
                ResolveRuntimeCard(original.Id, desktop) is not { } current ||
                !MatchesHistoryOwner(original, current, folder, ResolveCardFolder(new(current))))
                return "This card has changed. Reopen project history.";
            if (IsAgentSessionLive(original.Id)) return "Stop the agent on the original card before resuming.";
            if (!Directory.Exists(folder)) return "The project folder is unavailable.";
            return null;
        }

        var dialog = new ProjectHistoryWindow(folder, cards, CheckOwner);
        if (ShowCanvasModal(dialog) != true || dialog.ResumeEntry is not { } entry || CheckOwner(entry) != null) return;
        var selected = owners[entry.Card.CardId];
        _ = OpenAgentConversationAsync(selected, ResolveCardFolder(new(selected)), entry.Conversation.SessionId, dialog.Fork);
    }
}
