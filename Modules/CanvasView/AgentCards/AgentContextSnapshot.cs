using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace CanvasDesktop.CanvasView;

// These value types keep the snapshot wire format independent of annotation geometry.
public readonly record struct AgentContextPoint(
    [property: JsonPropertyName("x"), JsonRequired] double X,
    [property: JsonPropertyName("y"), JsonRequired] double Y)
{
    public AgentContextPoint(CanvasPoint point) : this(point.X, point.Y) { }
    public CanvasPoint ToCanvasPoint() => new(X, Y);
}

public readonly record struct AgentContextBounds(
    [property: JsonPropertyName("x"), JsonRequired] double X,
    [property: JsonPropertyName("y"), JsonRequired] double Y,
    [property: JsonPropertyName("width"), JsonRequired] double Width,
    [property: JsonPropertyName("height"), JsonRequired] double Height)
{
    public AgentContextBounds(CanvasRect bounds) : this(bounds.X, bounds.Y, bounds.Width, bounds.Height) { }

    internal bool IsValid() => double.IsFinite(X) && double.IsFinite(Y)
        && double.IsFinite(Width) && Width > 0 && double.IsFinite(Height) && Height > 0
        && double.IsFinite(X + Width) && double.IsFinite(Y + Height);
}

public sealed record AgentContextNote(
    [property: JsonPropertyName("id"), JsonRequired] Guid Id,
    [property: JsonPropertyName("text"), JsonRequired] string Text,
    [property: JsonPropertyName("bounds"), JsonRequired] AgentContextBounds Bounds);

public sealed record AgentContextPlaceholder(
    [property: JsonPropertyName("id"), JsonRequired] Guid Id,
    [property: JsonPropertyName("title"), JsonRequired] string Title,
    [property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name,
    [property: JsonPropertyName("url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Url,
    [property: JsonPropertyName("path"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path,
    [property: JsonPropertyName("bounds"), JsonRequired] AgentContextBounds Bounds);

[JsonConverter(typeof(AgentContextZoneKindConverter))]
public enum AgentContextZoneKind
{
    [JsonStringEnumMemberName("project")] Project,
    [JsonStringEnumMemberName("mission")] Mission,
    [JsonStringEnumMemberName("temporary")] Temporary
}

internal sealed class AgentContextZoneKindConverter() :
    JsonStringEnumConverter<AgentContextZoneKind>(namingPolicy: null, allowIntegerValues: false);

public sealed record AgentContextZone(
    [property: JsonPropertyName("id"), JsonRequired] Guid Id,
    [property: JsonPropertyName("name"), JsonRequired] string Name,
    [property: JsonPropertyName("kind"), JsonRequired] AgentContextZoneKind Kind,
    [property: JsonPropertyName("bounds"), JsonRequired] AgentContextBounds Bounds,
    [property: JsonPropertyName("parentId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ParentId,
    ImmutableArray<Guid> MemberIds)
{
    [JsonPropertyName("memberIds"), JsonRequired]
    public ImmutableArray<Guid> MemberIds
    {
        get;
        init => field = value.IsDefault ? [] : value.Order().ToImmutableArray();
    } = MemberIds.IsDefault ? [] : MemberIds.Order().ToImmutableArray();

    public bool Equals(AgentContextZone? other) => ReferenceEquals(this, other) || (other != null
        && Id == other.Id && Name == other.Name && Kind == other.Kind && Bounds == other.Bounds
        && ParentId == other.ParentId && MemberIds.AsSpan().SequenceEqual(other.MemberIds.AsSpan()));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        hash.Add(Name);
        hash.Add(Kind);
        hash.Add(Bounds);
        hash.Add(ParentId);
        foreach (var id in MemberIds) hash.Add(id);
        return hash.ToHashCode();
    }
}

public sealed record AgentContextLink(
    [property: JsonPropertyName("id"), JsonRequired] Guid Id,
    [property: JsonPropertyName("sourceId"), JsonRequired] Guid SourceId,
    [property: JsonPropertyName("targetId"), JsonRequired] Guid TargetId,
    [property: JsonPropertyName("description"), JsonRequired] string Description,
    [property: JsonPropertyName("routing"), JsonRequired] ConnectorRouting Routing);

public sealed record AgentContextSnapshot
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("version"), JsonRequired]
    public int Version { get; init; }
    [JsonPropertyName("desktopId"), JsonRequired]
    public Guid DesktopId { get; init; }
    [JsonPropertyName("capturedAtUtc"), JsonRequired]
    public DateTimeOffset CapturedAtUtc { get; init; }
    [JsonPropertyName("center"), JsonRequired]
    public AgentContextPoint Center { get; init; }
    [JsonPropertyName("radius"), JsonRequired]
    public double Radius { get; init; }

    [JsonPropertyName("notes"), JsonRequired]
    public ImmutableArray<AgentContextNote> Notes
    {
        get;
        init => field = value.IsDefault ? [] : value.OrderBy(note => note?.Id).ToImmutableArray();
    }

    [JsonPropertyName("placeholders"), JsonRequired]
    public ImmutableArray<AgentContextPlaceholder> Placeholders
    {
        get;
        init => field = value.IsDefault ? [] : value.OrderBy(item => item?.Id).ToImmutableArray();
    }

    [JsonPropertyName("zones"), JsonRequired]
    public ImmutableArray<AgentContextZone> Zones
    {
        get;
        init => field = value.IsDefault ? [] : value.OrderBy(zone => zone?.Id).ToImmutableArray();
    }

    [JsonPropertyName("links"), JsonRequired]
    public ImmutableArray<AgentContextLink> Links
    {
        get;
        init => field = value.IsDefault ? [] : value.OrderBy(link => link?.Id).ToImmutableArray();
    }

    [JsonConstructor]
    public AgentContextSnapshot(int version, Guid desktopId, DateTimeOffset capturedAtUtc, AgentContextPoint center,
        double radius, ImmutableArray<AgentContextNote> notes, ImmutableArray<AgentContextPlaceholder> placeholders,
        ImmutableArray<AgentContextZone> zones, ImmutableArray<AgentContextLink> links)
    {
        Version = version;
        DesktopId = desktopId;
        CapturedAtUtc = capturedAtUtc;
        Center = center;
        Radius = radius;
        Notes = notes;
        Placeholders = placeholders;
        Zones = zones;
        Links = links;
    }

    public bool Equals(AgentContextSnapshot? other) => ReferenceEquals(this, other) || (other != null
        && Version == other.Version && DesktopId == other.DesktopId && CapturedAtUtc.EqualsExact(other.CapturedAtUtc)
        && Center == other.Center && Radius.Equals(other.Radius)
        && Notes.AsSpan().SequenceEqual(other.Notes.AsSpan())
        && Placeholders.AsSpan().SequenceEqual(other.Placeholders.AsSpan())
        && Zones.AsSpan().SequenceEqual(other.Zones.AsSpan())
        && Links.AsSpan().SequenceEqual(other.Links.AsSpan()));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Version);
        hash.Add(DesktopId);
        hash.Add(CapturedAtUtc);
        hash.Add(CapturedAtUtc.Offset);
        hash.Add(Center);
        hash.Add(Radius);
        foreach (var note in Notes) hash.Add(note);
        foreach (var item in Placeholders) hash.Add(item);
        foreach (var zone in Zones) hash.Add(zone);
        foreach (var link in Links) hash.Add(link);
        return hash.ToHashCode();
    }

    internal void Validate(Guid desktopId)
    {
        if (Version != CurrentVersion || DesktopId != desktopId || CapturedAtUtc == default
            || CapturedAtUtc.Offset != TimeSpan.Zero || !AnnotationDocument.ValidPoint(Center.ToCanvasPoint())
            || !double.IsFinite(Radius) || Radius is < AgentContextRadiusSession.MinimumRadius or > AgentContextRadiusSession.MaximumRadius)
            throw new ArgumentException("Invalid frozen context metadata.");

        var nodes = new HashSet<Guid>();
        bool AddNode(Guid id, AgentContextBounds bounds) => id != Guid.Empty && bounds.IsValid() && nodes.Add(id);
        if (Notes.Any(note => note == null || note.Text == null || !AddNode(note.Id, note.Bounds))
            || Placeholders.Any(item => item == null || item.Title == null || !AddNode(item.Id, item.Bounds))
            || Zones.Any(zone => zone == null || zone.Name == null || !Enum.IsDefined(zone.Kind) || !AddNode(zone.Id, zone.Bounds)))
            throw new ArgumentException("Frozen context contains invalid or duplicate node IDs or bounds.");

        var zoneIds = Zones.Select(zone => zone.Id).ToHashSet();
        if (Zones.Any(zone => (zone.ParentId is { } parent && (parent == zone.Id || !zoneIds.Contains(parent)))
            || zone.MemberIds.Any(id => id == zone.Id || !nodes.Contains(id))
            || zone.MemberIds.Distinct().Count() != zone.MemberIds.Length))
            throw new ArgumentException("Frozen context contains invalid zone relationships.");

        var linkIds = new HashSet<Guid>();
        if (Links.Any(link => link == null || link.Id == Guid.Empty || !linkIds.Add(link.Id)
            || link.Description == null || !Enum.IsDefined(link.Routing)
            || !nodes.Contains(link.SourceId) || !nodes.Contains(link.TargetId)))
            throw new ArgumentException("Frozen context contains invalid links.");
    }
}
