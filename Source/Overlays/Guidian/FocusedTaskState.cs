using System;
using CanvasDesktop.Ai.Guidian;

namespace CanvasDesktop.Overlays;

internal enum FocusedTaskStatus
{
    Disconnected,
    Loading,
    Ready,
    Empty,
    Expired,
    Error
}

/// <summary>
/// Everything the focused task card draws, derived from one Guidian snapshot. Kept free of WPF
/// types so headless tests can cover every state without creating a window.
/// </summary>
internal sealed record FocusedTaskState(FocusedTaskStatus Status, string Title, string? Context,
    string? Tooltip = null, bool IsStale = false)
{
    internal const int MaximumTitleLength = 120;
    internal const string EmptyTitle = "Keine fokussierte Aufgabe";
    internal const string DisconnectedTitle = "Guidian nicht verbunden";
    internal const string LoadingTitle = "Fokussierte Aufgabe wird geladen…";
    internal const string ExpiredTitle = "Guidian erneut verbinden";
    internal const string ErrorTitle = "Guidian nicht erreichbar";

    public static FocusedTaskState From(GuidianSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return snapshot.State switch
        {
            GuidianConnectionState.Disconnected => new(FocusedTaskStatus.Disconnected, DisconnectedTitle,
                snapshot.Message ?? "Konto in den Einstellungen verbinden"),
            GuidianConnectionState.Connecting or GuidianConnectionState.Loading => new(FocusedTaskStatus.Loading,
                LoadingTitle, snapshot.Account?.Email),
            GuidianConnectionState.Expired => new(FocusedTaskStatus.Expired, ExpiredTitle,
                snapshot.Message ?? "Die Sitzung ist abgelaufen"),
            GuidianConnectionState.Error => new(FocusedTaskStatus.Error, ErrorTitle,
                snapshot.Message ?? "Verbindung prüfen und erneut versuchen", IsStale: snapshot.IsStale),
            _ => Ready(snapshot)
        };
    }

    /// <summary>Never invents a focus: without an aiFocus milestone the card stays empty.</summary>
    private static FocusedTaskState Ready(GuidianSnapshot snapshot)
    {
        if (snapshot.Focus is not { } focus)
            return new FocusedTaskState(FocusedTaskStatus.Empty, EmptyTitle, snapshot.Account?.Email);

        string context = focus.Kind == GuidianFocusKind.Subtask
            ? $"{focus.MilestoneTitle} · {focus.RoadmapTitle}"
            : focus.RoadmapTitle;
        return new FocusedTaskState(FocusedTaskStatus.Ready, Truncate(focus.Title), Truncate(context),
            focus.Title, snapshot.IsStale);
    }

    internal static string Truncate(string value)
        => value.Length <= MaximumTitleLength ? value : value[..(MaximumTitleLength - 1)] + "…";
}
