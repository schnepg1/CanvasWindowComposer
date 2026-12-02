using System;
using System.Collections.Generic;
using System.Linq;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Agent;

[Flags]
internal enum SkillProvenance
{
    None = 0,
    Project = 1,
    Team = 2,
    Agent = 4
}

internal sealed record ResolvedSkillEntry(SkillManifest Manifest, SkillProvenance Provenance);

internal sealed record ResolvedCardSkills(
    IReadOnlyList<ResolvedSkillEntry> ActiveSkills,
    IReadOnlyList<string> SuppressedProjectSkillIds,
    IReadOnlyList<string> SuppressedTeamSkillIds,
    bool IgnoreProjectSkills,
    bool IgnoreTeamSkills);

internal static class SkillInheritanceResolver
{
    public static ResolvedCardSkills Resolve(
        CanvasAnnotation card,
        IEnumerable<WorkspaceZone> zones,
        SkillLibraryService library)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(library);

        return Resolve(card, zones, library.FindById);
    }

    internal static ResolvedCardSkills Resolve(
        CanvasAnnotation card,
        IEnumerable<WorkspaceZone> zones,
        Func<string, SkillManifest?> findSkill)
    {
        ArgumentNullException.ThrowIfNull(card);
        ArgumentNullException.ThrowIfNull(zones);
        ArgumentNullException.ThrowIfNull(findSkill);

        var zoneList = zones as IReadOnlyList<WorkspaceZone> ?? zones.ToList();
        var projectZone = AgentCardContext.ProjectAt(zoneList, card);
        var teamZone = FindTeamZone(zoneList, card);
        var skillsSlot = card.AgentPlugs?.Slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);

        bool ignoreProject = teamZone?.IgnoreProjectSkills == true || skillsSlot?.IgnoreProjectSkills == true;
        bool ignoreTeam = skillsSlot?.IgnoreTeamSkills == true;

        var orderedIds = new List<string>();
        var merged = new Dictionary<string, (SkillManifest Manifest, SkillProvenance Provenance)>(StringComparer.OrdinalIgnoreCase);
        var suppressedProject = new List<string>();
        var suppressedTeam = new List<string>();

        if (projectZone?.SkillIds is { Count: > 0 } projectSkills)
        {
            if (ignoreProject)
            {
                CollectDistinctIds(projectSkills, suppressedProject);
            }
            else
            {
                AddLayer(projectSkills, SkillProvenance.Project);
            }
        }

        if (teamZone?.SkillIds is { Count: > 0 } teamSkills)
        {
            if (ignoreTeam)
            {
                CollectDistinctIds(teamSkills, suppressedTeam);
            }
            else
            {
                AddLayer(teamSkills, SkillProvenance.Team);
            }
        }

        if (skillsSlot?.SelectedSkillIds is { IsDefaultOrEmpty: false } agentSkills)
        {
            AddLayer(agentSkills, SkillProvenance.Agent);
        }

        var active = new List<ResolvedSkillEntry>(orderedIds.Count);
        foreach (string id in orderedIds)
        {
            var entry = merged[id];
            active.Add(new ResolvedSkillEntry(entry.Manifest, entry.Provenance));
        }

        return new ResolvedCardSkills(
            active,
            suppressedProject,
            suppressedTeam,
            ignoreProject,
            ignoreTeam);

        void AddLayer(IEnumerable<string> skillIds, SkillProvenance layer)
        {
            foreach (string rawId in skillIds)
            {
                if (string.IsNullOrWhiteSpace(rawId))
                    continue;

                var manifest = findSkill(rawId.Trim());
                if (manifest == null)
                    continue;

                if (merged.TryGetValue(manifest.Id, out var existing))
                {
                    merged[manifest.Id] = (existing.Manifest, existing.Provenance | layer);
                }
                else
                {
                    orderedIds.Add(manifest.Id);
                    merged[manifest.Id] = (manifest, layer);
                }
            }
        }
    }

    internal static WorkspaceZone? FindTeamZone(IEnumerable<WorkspaceZone> zones, CanvasAnnotation card)
    {
        var zoneList = zones as IReadOnlyList<WorkspaceZone> ?? zones.ToList();

        if (!string.IsNullOrWhiteSpace(card.AgentTaskId))
        {
            var byTaskId = zoneList.FirstOrDefault(z =>
                z.DesktopId == card.DesktopId
                && z.IsMission
                && !z.IsTemporaryArea
                && string.Equals(z.AgentTaskId, card.AgentTaskId, StringComparison.Ordinal));
            if (byTaskId != null)
                return byTaskId;
        }

        return zoneList
            .Where(z => z.DesktopId == card.DesktopId
                && z.IsMission
                && !z.IsTemporaryArea
                && CanvasSelection.Contains(new(z.Bounds.X, z.Bounds.Y, z.Bounds.W, z.Bounds.H), card.A))
            .OrderBy(z => z.Bounds.W * z.Bounds.H)
            .ThenBy(z => z.Id)
            .FirstOrDefault();
    }

    private static void CollectDistinctIds(IEnumerable<string> source, List<string> target)
    {
        var seen = new HashSet<string>(target, StringComparer.OrdinalIgnoreCase);
        foreach (string rawId in source)
        {
            if (string.IsNullOrWhiteSpace(rawId))
                continue;
            string trimmed = rawId.Trim();
            if (seen.Add(trimmed))
                target.Add(trimmed);
        }
    }
}
