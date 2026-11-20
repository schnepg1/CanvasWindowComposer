using System.Collections.Immutable;

namespace CanvasDesktop.CanvasView;

public enum AgentPlugKind { Role, Context, KnowledgeBrain, Rules }

public static class AgentPlugDocking
{
    public static bool AcceptsText(AgentPlugKind kind) =>
        kind is AgentPlugKind.Role or AgentPlugKind.Context or AgentPlugKind.Rules;

    public static bool IsEligible(CanvasAnnotation item) =>
        item.Kind == AnnotationKind.Text && item.AgentTaskId.Length == 0
        && !item.InBackground && !item.InInventory;
}

public sealed record AgentPlugSlotState(
    AgentPlugKind Kind,
    bool Deployed,
    CanvasPoint RelativeOffset,
    Guid? DockedTextCardId = null,
    CanvasPoint? ContextCenter = null,
    double? ContextRadius = null,
    string? SelectedBrainId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    AgentContextSnapshot? FrozenContext = null);

public sealed record AgentCardPlugsState
{
    public const double CompactCardWorldHeight = 60;

    public bool Expanded { get; init; }
    public ImmutableArray<AgentPlugSlotState>? Slots
    {
        get;
        init => field = value is { IsDefaultOrEmpty: false } slots
            ? ImmutableArray.Create(slots.AsSpan())
            : null;
    }

    public AgentCardPlugsState(bool Expanded = false, ImmutableArray<AgentPlugSlotState>? Slots = null)
    {
        this.Expanded = Expanded;
        this.Slots = Slots;
    }

    public bool Equals(AgentCardPlugsState? other) =>
        ReferenceEquals(this, other) || (other is not null && Expanded == other.Expanded
            && SlotsByKind().SequenceEqual(other.SlotsByKind()));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Expanded);
        foreach (var slot in SlotsByKind()) hash.Add(slot);
        return hash.ToHashCode();
    }

    private IEnumerable<AgentPlugSlotState> SlotsByKind() =>
        (Slots ?? []).OrderBy(slot => slot?.Kind);
}
