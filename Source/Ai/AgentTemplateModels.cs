using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop.Agent;

internal sealed record AgentTemplate(
    Guid Id,
    string Name,
    string ProfileId,
    string? RoleText,
    string? RulesText,
    IReadOnlyList<string> SkillIds,
    bool IgnoreProjectSkills,
    bool IgnoreTeamSkills,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    public bool Equals(AgentTemplate? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Id == other.Id
            && string.Equals(Name, other.Name, StringComparison.Ordinal)
            && string.Equals(ProfileId, other.ProfileId, StringComparison.Ordinal)
            && string.Equals(RoleText, other.RoleText, StringComparison.Ordinal)
            && string.Equals(RulesText, other.RulesText, StringComparison.Ordinal)
            && (SkillIds ?? []).SequenceEqual(other.SkillIds ?? [], StringComparer.OrdinalIgnoreCase)
            && IgnoreProjectSkills == other.IgnoreProjectSkills
            && IgnoreTeamSkills == other.IgnoreTeamSkills
            && CreatedAtUtc == other.CreatedAtUtc
            && UpdatedAtUtc == other.UpdatedAtUtc;
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Id);
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(ProfileId, StringComparer.Ordinal);
        hash.Add(RoleText, StringComparer.Ordinal);
        hash.Add(RulesText, StringComparer.Ordinal);
        if (SkillIds != null)
        {
            foreach (var id in SkillIds)
                hash.Add(id, StringComparer.OrdinalIgnoreCase);
        }
        hash.Add(IgnoreProjectSkills);
        hash.Add(IgnoreTeamSkills);
        hash.Add(CreatedAtUtc);
        hash.Add(UpdatedAtUtc);
        return hash.ToHashCode();
    }
}

internal sealed class AgentTemplateFileDocument
{
    public int Version { get; set; } = 1;
    public List<AgentTemplate> Templates { get; set; } = [];
}
