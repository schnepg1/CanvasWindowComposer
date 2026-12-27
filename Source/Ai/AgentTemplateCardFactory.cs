using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Agent;

/// <summary>
/// Builds a new agent card <see cref="CanvasAnnotation"/> along with its docked Role/Rules notes
/// and <see cref="AgentPlugKind.Skills"/> slot from an <see cref="AgentTemplate"/>.
/// </summary>
internal static class AgentTemplateCardFactory
{
    internal const double DefaultNoteWidth = 220;
    internal const double DefaultNoteHeight = 120;
    private const double DefaultPlugOffsetDistance = 56;

    public static IReadOnlyList<CanvasAnnotation> BuildCardBatch(
        AgentTemplate template,
        Guid desktopId,
        CanvasPoint worldPosition,
        string? taskId = null,
        string? workingFolder = null,
        double cardWidth = SubagentPlacementPlanner.FullCardWidth,
        double cardHeight = SubagentPlacementPlanner.FullCardHeight)
    {
        ArgumentNullException.ThrowIfNull(template);

        var profile = HerdrSessions.FindAgent(template.ProfileId);
        string cardName = string.IsNullOrWhiteSpace(template.Name)
            ? profile.DisplayName
            : template.Name.Trim();

        var cardId = Guid.NewGuid();
        var cardBounds = new CanvasRect(worldPosition.X, worldPosition.Y, cardWidth, cardHeight);

        var items = new List<CanvasAnnotation>();
        var slots = new List<AgentPlugSlotState>();

        if (!string.IsNullOrWhiteSpace(template.RoleText))
        {
            var roleNote = new CanvasAnnotation(
                Guid.NewGuid(),
                desktopId,
                AnnotationKind.Text,
                new CanvasPoint(worldPosition.X, worldPosition.Y),
                new CanvasPoint(worldPosition.X + DefaultNoteWidth, worldPosition.Y + DefaultNoteHeight),
                Text: template.RoleText.Trim());
            items.Add(roleNote);
            slots.Add(new AgentPlugSlotState(
                AgentPlugKind.Role,
                Deployed: true,
                RelativeOffset: DefaultRelativeOffset(AgentPlugKind.Role, cardWidth, cardHeight),
                DockedTextCardId: roleNote.Id));
        }

        if (!string.IsNullOrWhiteSpace(template.RulesText))
        {
            var rulesNote = new CanvasAnnotation(
                Guid.NewGuid(),
                desktopId,
                AnnotationKind.Text,
                new CanvasPoint(worldPosition.X, worldPosition.Y),
                new CanvasPoint(worldPosition.X + DefaultNoteWidth, worldPosition.Y + DefaultNoteHeight),
                Text: template.RulesText.Trim());
            items.Add(rulesNote);
            slots.Add(new AgentPlugSlotState(
                AgentPlugKind.Rules,
                Deployed: true,
                RelativeOffset: DefaultRelativeOffset(AgentPlugKind.Rules, cardWidth, cardHeight),
                DockedTextCardId: rulesNote.Id));
        }

        var normalizedSkills = (template.SkillIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();

        if (!normalizedSkills.IsDefaultOrEmpty || template.IgnoreProjectSkills || template.IgnoreTeamSkills)
        {
            slots.Add(new AgentPlugSlotState(
                AgentPlugKind.Skills,
                Deployed: true,
                RelativeOffset: DefaultRelativeOffset(AgentPlugKind.Skills, cardWidth, cardHeight),
                SelectedSkillIds: normalizedSkills.IsDefaultOrEmpty ? null : normalizedSkills,
                IgnoreProjectSkills: template.IgnoreProjectSkills,
                IgnoreTeamSkills: template.IgnoreTeamSkills));
        }

        var card = new CanvasAnnotation(
            cardId,
            desktopId,
            AnnotationKind.Text,
            new CanvasPoint(cardBounds.X, cardBounds.Y),
            new CanvasPoint(cardBounds.Right, cardBounds.Bottom),
            Text: cardName,
            AgentTaskId: string.IsNullOrWhiteSpace(taskId) ? cardId.ToString("N") : taskId.Trim(),
            AgentRole: profile.Id)
        {
            AgentWorkingFolder = string.IsNullOrWhiteSpace(workingFolder) ? null : workingFolder,
            AgentPlugs = slots.Count > 0
                ? new AgentCardPlugsState(Expanded: true, Slots: [.. slots])
                : null
        };

        items.Insert(0, card);
        return items;
    }

    internal static CanvasPoint DefaultRelativeOffset(AgentPlugKind kind, double width, double height)
    {
        var normal = AgentCardLayout.PlugSockets[(int)kind].Normal;
        return new CanvasPoint(
            width * (1 + normal.X) / 2 + normal.X * DefaultPlugOffsetDistance,
            height * (1 + normal.Y) / 2 + normal.Y * DefaultPlugOffsetDistance);
    }
}
