using System.Collections.Immutable;

namespace CanvasDesktop.CanvasView;

public readonly record struct AgentContextAnnotationSource(CanvasAnnotation Item, bool HiddenByDocking);

public readonly record struct AgentContextPlaceholderSource(
    Guid Id, Guid DesktopId, string Title, string? Name, string? WebUrl, string? Target, string? ExecutablePath,
    CanvasRect Bounds, bool InInventory = false, bool PinnedToScreen = false);

public readonly record struct AgentContextZoneSource(Guid DesktopId, AgentContextZone Zone, bool InInventory = false);

public static class AgentContextExtractor
{
    public static AgentContextSnapshot Capture(Guid desktopId, DateTimeOffset capturedAtUtc, CanvasPoint center,
        double radius, IReadOnlyList<AgentContextAnnotationSource> annotations,
        IReadOnlyList<AgentContextPlaceholderSource> placeholders, IReadOnlyList<AgentContextZoneSource> zones)
    {
        var visibleAnnotations = annotations.Where(source => !source.HiddenByDocking
            && !source.Item.InInventory && source.Item.DesktopId == desktopId).Select(source => source.Item).ToArray();
        // Generated replies are outputs, not implicit instructions or context for the next turn.
        var freeNotes = visibleAnnotations.Where(note => note.Kind == AnnotationKind.Text && note.AgentTaskId.Length == 0
            && note.AgentOutputOwnerId == null).ToArray();
        var visiblePlaces = placeholders.Where(item => item.DesktopId == desktopId && !item.InInventory && !item.PinnedToScreen).ToArray();
        var visibleAreas = zones.Where(source => source.DesktopId == desktopId && !source.InInventory).Select(source => source.Zone).ToArray();
        var notes = freeNotes.Where(note => Intersects(center, radius, new(note.Bounds)))
            .Select(note => new AgentContextNote(note.Id, note.Text, new(note.Bounds))).ToImmutableArray();
        var places = visiblePlaces.Where(item => Intersects(center, radius, new(item.Bounds)))
            .Select(CapturePlaceholder).ToImmutableArray();
        var areas = visibleAreas.Where(zone => Intersects(center, radius, zone.Bounds)).ToArray();
        var areaIds = areas.Select(zone => zone.Id).ToHashSet();
        var nodeIds = notes.Select(note => note.Id).Concat(places.Select(item => item.Id)).Concat(areaIds).ToHashSet();
        // A captured ID has to identify a single source even if one candidate lies outside the radius.
        var resolved = new HashSet<Guid>();
        var sourceIds = freeNotes.Select(note => note.Id).Concat(visiblePlaces.Select(item => item.Id))
            .Concat(visibleAreas.Select(zone => zone.Id));
        if (sourceIds.Any(id => nodeIds.Contains(id) && !resolved.Add(id)))
            throw new ArgumentException("Frozen context contains ambiguous source IDs.");
        var links = visibleAnnotations.Where(link => link.Kind == AnnotationKind.Arrow
            && !link.SourceEphemeral && !link.TargetEphemeral
            && link.SourceId is { } from && nodeIds.Contains(from) && link.TargetId is { } to && nodeIds.Contains(to))
            .Select(link => new AgentContextLink(link.Id, link.SourceId!.Value, link.TargetId!.Value,
                link.Text, link.Routing)).ToImmutableArray();

        var snapshot = new AgentContextSnapshot(AgentContextSnapshot.CurrentVersion, desktopId, capturedAtUtc,
            new(center), radius, notes, places, areas.Select(zone => zone with
            {
                ParentId = zone.ParentId is { } parent && areaIds.Contains(parent) ? parent : null,
                MemberIds = zone.MemberIds.Where(nodeIds.Contains).Distinct().ToImmutableArray()
            }).ToImmutableArray(), links);
        snapshot.Validate(desktopId);
        return snapshot;
    }

    private static AgentContextPlaceholder CapturePlaceholder(AgentContextPlaceholderSource item)
    {
        var target = Optional(item.Target);
        string? url = Optional(item.WebUrl);
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            url ??= target;
            target = null;
        }
        var path = target ?? (url == null ? Optional(item.ExecutablePath) : null);
        return new(item.Id, item.Title, Optional(item.Name), url, path, new(item.Bounds));
    }

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    internal static bool Intersects(CanvasPoint center, double radius, AgentContextBounds bounds)
    {
        if (!bounds.IsValid()) throw new ArgumentException("Invalid stored context bounds.");
        double dx = center.X - Math.Clamp(center.X, bounds.X, bounds.X + bounds.Width);
        double dy = center.Y - Math.Clamp(center.Y, bounds.Y, bounds.Y + bounds.Height);
        return dx * dx + dy * dy <= radius * radius;
    }
}
