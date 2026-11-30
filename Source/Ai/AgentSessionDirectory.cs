using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

/// <summary>How a live Herdr terminal relates to an agent card on the canvas.</summary>
internal enum AgentSessionLinkState
{
    /// <summary>The card exists on the current desktop and can be visited.</summary>
    Linked,
    /// <summary>The card exists, but on a different virtual desktop.</summary>
    OtherDesktop,
    /// <summary>The card exists inside the backpack.</summary>
    InBackpack,
    /// <summary>The session was started by a Canvas card that no longer exists.</summary>
    Orphaned,
    /// <summary>The terminal was not started by Canvas, so no card ever existed.</summary>
    External
}

/// <summary>Immutable canvas-side facts about a card, resolved by the host.</summary>
internal sealed record AgentSessionCardLocation(
    Guid CardId,
    string Title,
    Guid DesktopId,
    CanvasRect Bounds,
    bool InInventory,
    string? WorkingFolder,
    string AgentRole = "",
    string? RoleText = null);

/// <summary>One agent card, or one live session whose card is gone, ready for display and a camera flight.</summary>
internal sealed record AgentSessionEntry(
    string Address,
    string SessionName,
    string Title,
    string AgentLabel,
    string AgentAccent,
    string ProjectFolder,
    string ProjectName,
    string? AgentState,
    AgentSessionLinkState Link,
    Guid? CardId,
    CanvasRect? CardBounds,
    string? RoleText = null)
{
    /// <summary>False for an agent card that has no live terminal session right now.</summary>
    public bool HasSession => Address.Length > 0;

    public bool CanFly => Link == AgentSessionLinkState.Linked && CardId is not null;

    public string LinkLabel => Link switch
    {
        AgentSessionLinkState.Linked => "",
        AgentSessionLinkState.OtherDesktop => "On another desktop",
        AgentSessionLinkState.InBackpack => "In backpack",
        AgentSessionLinkState.Orphaned => "Orphaned",
        _ => "External"
    };

    public string LinkHint => Link switch
    {
        AgentSessionLinkState.Linked => "Fly the camera to this agent card",
        AgentSessionLinkState.OtherDesktop => "The agent card is on another virtual desktop",
        AgentSessionLinkState.InBackpack => "The agent card is in the backpack",
        AgentSessionLinkState.Orphaned => "This session outlived its agent card; no canvas location is linked",
        _ => "This terminal was not started by a Canvas agent card"
    };
}

internal sealed record AgentSessionProject(string Folder, string Name, IReadOnlyList<AgentSessionEntry> Sessions);

/// <summary>Agents grouped by project folder, sorted for a stable drawer.</summary>
internal sealed record AgentSessionDirectory(IReadOnlyList<AgentSessionProject> Projects)
{
    public static AgentSessionDirectory Empty { get; } = new([]);

    public int TotalCount => Projects.Sum(p => p.Sessions.Count);
    public int SessionCount => Projects.Sum(p => p.Sessions.Count(s => s.HasSession));
    public int ProjectCount => Projects.Count;
    public int LinkedCount => Projects.Sum(p => p.Sessions.Count(s => s.Link == AgentSessionLinkState.Linked));
    public int OrphanedCount => Projects.Sum(p => p.Sessions.Count(s => s.Link == AgentSessionLinkState.Orphaned));
    public int ExternalCount => Projects.Sum(p => p.Sessions.Count(s => s.Link == AgentSessionLinkState.External));
}

/// <summary>
/// Pure projection of agent cards and Herdr terminals onto project groups. Agent cards are the
/// definition of an agent, so a card appears even while no session is running for it; terminals
/// whose card is gone stay visible as orphaned rows. UI and process access stay outside so the
/// grouping rules remain unit-testable.
/// </summary>
internal static class AgentSessionDirectoryBuilder
{
    public static AgentSessionDirectory Build(
        IEnumerable<HerdrSessions.Terminal> terminals,
        Guid currentDesktop,
        Func<Guid, AgentSessionCardLocation?> locateCard,
        Func<IReadOnlyList<AgentSessionCardLocation>>? listCards = null)
    {
        var locations = new Dictionary<Guid, AgentSessionCardLocation?>();
        AgentSessionCardLocation? Locate(Guid id)
        {
            if (!locations.TryGetValue(id, out var cached))
                locations[id] = cached = locateCard(id);
            return cached;
        }

        var sessions = terminals
            .Where(t => t.IsLive)
            .GroupBy(t => t.Address, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToArray();

        var cards = (listCards?.Invoke() ?? [])
            .GroupBy(card => card.CardId)
            .Select(g => g.First())
            .ToArray();

        if (cards.Length == 0)
            return Group(sessions.Select(terminal => BuildSessionEntry(terminal, currentDesktop, Locate)));

        var cardsById = cards.ToDictionary(card => card.CardId);
        var sessionByCard = new Dictionary<Guid, HerdrSessions.Terminal>();
        var merged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var terminal in sessions)
        {
            if (CardIdOf(terminal) is not { } cardId || !cardsById.ContainsKey(cardId)) continue;
            if (sessionByCard.TryAdd(cardId, terminal)) merged.Add(terminal.Address);
        }

        var entries = new List<AgentSessionEntry>(cards.Length + sessions.Length);
        foreach (var card in cards)
        {
            sessionByCard.TryGetValue(card.CardId, out var terminal);
            entries.Add(BuildCardEntry(card, terminal, currentDesktop));
        }
        foreach (var terminal in sessions)
        {
            if (merged.Contains(terminal.Address)) continue;
            if (CardIdOf(terminal) is { } cardId && cardsById.ContainsKey(cardId)) continue;
            entries.Add(BuildSessionEntry(terminal, currentDesktop, Locate));
        }

        return Group(entries);
    }

    private static AgentSessionEntry BuildCardEntry(
        AgentSessionCardLocation card,
        HerdrSessions.Terminal? terminal,
        Guid currentDesktop)
    {
        var link = card.InInventory ? AgentSessionLinkState.InBackpack
            : card.DesktopId != currentDesktop ? AgentSessionLinkState.OtherDesktop
            : AgentSessionLinkState.Linked;
        var profile = HerdrSessions.FindAgent(card.AgentRole);
        string folder = NormalizeFolder(terminal?.WorkingDirectory) ?? NormalizeFolder(card.WorkingFolder) ?? "";
        string title = string.IsNullOrWhiteSpace(card.Title) ? profile.DisplayName : card.Title;

        return new AgentSessionEntry(
            terminal?.Address ?? "", terminal?.Name ?? "", title, profile.DisplayName, profile.AccentColorHex, folder,
            ProjectNameFor(folder), terminal?.AgentState, link, card.CardId, card.Bounds, card.RoleText);
    }

    private static AgentSessionEntry BuildSessionEntry(
        HerdrSessions.Terminal terminal,
        Guid currentDesktop,
        Func<Guid, AgentSessionCardLocation?> locateCard)
    {
        var cardId = CardIdOf(terminal);
        var location = cardId is { } id ? locateCard(id) : null;
        var link = cardId is null ? AgentSessionLinkState.External
            : location is null ? AgentSessionLinkState.Orphaned
            : location.InInventory ? AgentSessionLinkState.InBackpack
            : location.DesktopId != currentDesktop ? AgentSessionLinkState.OtherDesktop
            : AgentSessionLinkState.Linked;

        var profile = HerdrSessions.FindAgentForExecutable(terminal.AgentExecutable);
        string agentLabel = profile?.DisplayName ?? AgentLabelFor(terminal.AgentExecutable);
        string accent = profile?.AccentColorHex ?? "#94A3B8";
        string folder = NormalizeFolder(terminal.WorkingDirectory) ?? NormalizeFolder(location?.WorkingFolder) ?? "";
        string title = !string.IsNullOrWhiteSpace(location?.Title) ? location.Title
            : IsCardName(terminal.Name) ? agentLabel
            : !string.IsNullOrWhiteSpace(terminal.Name) ? terminal.Name!
            : agentLabel;

        return new AgentSessionEntry(
            terminal.Address, terminal.Name ?? "", title, agentLabel, accent, folder,
            ProjectNameFor(folder), terminal.AgentState, link, cardId, location?.Bounds, location?.RoleText);
    }

    private static AgentSessionDirectory Group(IEnumerable<AgentSessionEntry> entries)
    {
        var projects = entries
            .GroupBy(e => e.ProjectFolder, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AgentSessionProject(
                g.Key, ProjectNameFor(g.Key),
                g.OrderBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(e => e.Address, StringComparer.OrdinalIgnoreCase)
                    .ToArray()))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(p => p.Folder, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new(projects);
    }

    private static Guid? CardIdOf(HerdrSessions.Terminal terminal)
        => terminal.CardId ?? ParseCardName(terminal.Name);

    internal static Guid? ParseCardName(string? name)
        => Guid.TryParseExact(name, "N", out var id) ? id : null;

    private static bool IsCardName(string? name) => ParseCardName(name) is not null;

    internal static string ProjectNameFor(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "No project folder";
        var trimmed = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static string? NormalizeFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        var trimmed = folder.Trim();
        return Path.IsPathFullyQualified(trimmed)
            ? trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : trimmed;
    }

    private static string AgentLabelFor(string? executable)
    {
        if (string.IsNullOrWhiteSpace(executable)) return "Terminal";
        var name = Path.GetFileNameWithoutExtension(executable);
        return string.IsNullOrWhiteSpace(name) ? "Terminal" : name;
    }
}