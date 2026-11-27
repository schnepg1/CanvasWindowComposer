using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace CanvasDesktop.CanvasView;

public enum AgentPlugKind { Role, Context, KnowledgeBrain, Rules, Skills }

public static class AgentPlugDocking
{
    public static bool AcceptsText(AgentPlugKind kind) =>
        kind is AgentPlugKind.Role or AgentPlugKind.Context or AgentPlugKind.Rules;

    public static bool AcceptsSkills(AgentPlugKind kind) =>
        kind == AgentPlugKind.Skills;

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
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    AgentContextSnapshot? FrozenContext = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ImmutableArray<string>? SelectedSkillIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool IgnoreProjectSkills = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool IgnoreTeamSkills = false)
{
    public bool Equals(AgentPlugSlotState? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Kind == other.Kind
            && Deployed == other.Deployed
            && RelativeOffset.Equals(other.RelativeOffset)
            && DockedTextCardId == other.DockedTextCardId
            && Nullable.Equals(ContextCenter, other.ContextCenter)
            && Nullable.Equals(ContextRadius, other.ContextRadius)
            && string.Equals(SelectedBrainId, other.SelectedBrainId, StringComparison.Ordinal)
            && Equals(FrozenContext, other.FrozenContext)
            && SkillIdsEqual(SelectedSkillIds, other.SelectedSkillIds)
            && IgnoreProjectSkills == other.IgnoreProjectSkills
            && IgnoreTeamSkills == other.IgnoreTeamSkills;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Kind);
        hash.Add(Deployed);
        hash.Add(RelativeOffset);
        hash.Add(DockedTextCardId);
        hash.Add(ContextCenter);
        hash.Add(ContextRadius);
        hash.Add(SelectedBrainId, StringComparer.Ordinal);
        hash.Add(FrozenContext);
        if (SelectedSkillIds is { IsDefaultOrEmpty: false } skills)
        {
            foreach (var id in skills)
                hash.Add(id, StringComparer.OrdinalIgnoreCase);
        }
        hash.Add(IgnoreProjectSkills);
        hash.Add(IgnoreTeamSkills);
        return hash.ToHashCode();
    }

    private static bool SkillIdsEqual(ImmutableArray<string>? a, ImmutableArray<string>? b)
    {
        var left = a is { IsDefault: false } la ? la : ImmutableArray<string>.Empty;
        var right = b is { IsDefault: false } rb ? rb : ImmutableArray<string>.Empty;
        return left.SequenceEqual(right, StringComparer.OrdinalIgnoreCase);
    }
}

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
