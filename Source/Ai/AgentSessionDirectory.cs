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
    string? WorkingFolder);

/// <summary>One live Herdr session, ready for display and for a camera flight.</summary>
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
    CanvasRect? CardBounds)
{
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

/// <summary>Live sessions grouped by project folder, sorted for a stable drawer.</summary>
internal sealed record AgentSessionDirectory(IReadOnlyList<AgentSessionProject> Projects)
{
    public static AgentSessionDirectory Empty { get; } = new([]);

    public int TotalCount => Projects.Sum(p => p.Sessions.Count);
    public int ProjectCount => Projects.Count;
    public int LinkedCount => Projects.Sum(p => p.Sessions.Count(s => s.Link == AgentSessionLinkState.Linked));
    public int OrphanedCount => Projects.Sum(p => p.Sessions.Count(s => s.Link == AgentSessionLinkState.Orphaned));
    public int ExternalCount => Projects.Sum(p => p.Sessions.Count(s => s.Link == AgentSessionLinkState.External));
}

/// <summary>
/// Pure projection of Herdr terminals onto project groups and canvas card links.
/// UI and process access stay outside so the grouping rules remain unit-testable.
/// </summary>
internal static class AgentSessionDirectoryBuilder
{
    public static AgentSessionDirectory Build(
        IEnumerable<HerdrSessions.Terminal> terminals,
        Guid currentDesktop,
        Func<Guid, AgentSessionCardLocation?> locateCard)
    {
        var locations = new Dictionary<Guid, AgentSessionCardLocation?>();
        AgentSessionCardLocation? Locate(Guid id)
        {
            if (!locations.TryGetValue(id, out var cached))
                locations[id] = cached = locateCard(id);
            return cached;
        }

        var entries = terminals
            .Where(t => t.IsLive)
            .GroupBy(t => t.Address, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Select(t => BuildEntry(t, currentDesktop, Locate))
            .ToArray();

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

    private static AgentSessionEntry BuildEntry(
        HerdrSessions.Terminal terminal,
        Guid currentDesktop,
        Func<Guid, AgentSessionCardLocation?> locateCard)
    {
        var cardId = terminal.CardId ?? ParseCardName(terminal.Name);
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
            ProjectNameFor(folder), terminal.AgentState, link, cardId, location?.Bounds);
    }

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