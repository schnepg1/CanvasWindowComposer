using System;
using System.Collections.Generic;

namespace CanvasDesktop.Workspace;

internal sealed record ZoneView(Guid Id, string Name, string Color, WorldRect Bounds, int MemberCount = 0)
{
    public Guid? ParentId { get; init; }
    public int Depth { get; init; }
    public bool IsTemporaryArea { get; init; }
    public string AgentTaskId { get; init; } = "";
    public bool IsMission => AgentTaskId.Length != 0;
    public bool MissionPositionLocked { get; init; }
    public string? ProjectFolderPath { get; init; }
    public IReadOnlyList<string>? SkillIds { get; init; }
    public bool IgnoreProjectSkills { get; init; }
    public bool KanbanVisible { get; init; }
}
internal sealed record ZoneMemberView(Guid Id, string Title, bool Assigned, WorldRect Bounds, string Details = "");

internal interface IZoneCommands
{
    IReadOnlyList<ZoneView> Items { get; }
    event Action? Changed;
    bool Update(Guid id, string name, string color);
    bool Remove(Guid id);
    IReadOnlyList<ZoneMemberView> Members(Guid id);
    bool SetMembership(Guid id, IReadOnlyCollection<Guid> itemIds);
    bool SetSkills(Guid id, IReadOnlyCollection<string>? skillIds, bool ignoreProjectSkills);
    bool SetKanbanVisible(Guid id, bool visible);
}
