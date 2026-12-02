using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class SkillInheritanceTests : IDisposable
{
    private readonly string _tempRoot;

    public SkillInheritanceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "CanvasSkillInheritanceTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors in temp directory.
        }
    }

    private async Task<SkillLibraryService> CreateLibraryAsync(params string[] skillIds)
    {
        var lib = new SkillLibraryService(_tempRoot, enableWatcher: false);
        foreach (string id in skillIds)
        {
            await lib.AddOrUpdateLocalSkillAsync(id, id, $"Description for {id}", $"Body for {id}");
        }
        return lib;
    }

    private static CanvasAnnotation CreateAgentCard(Guid desktopId, string taskId = "team-1",
        ImmutableArray<string>? selectedSkills = null, bool ignoreProject = false, bool ignoreTeam = false,
        double x = 150, double y = 150)
    {
        var slot = new AgentPlugSlotState(
            AgentPlugKind.Skills,
            Deployed: true,
            RelativeOffset: new(0, 0),
            SelectedSkillIds: selectedSkills,
            IgnoreProjectSkills: ignoreProject,
            IgnoreTeamSkills: ignoreTeam);

        return new CanvasAnnotation(
            Guid.NewGuid(),
            desktopId,
            AnnotationKind.Text,
            new CanvasPoint(x, y),
            new CanvasPoint(x + 280, y + 180),
            "#38BDF8",
            Text: "Agent",
            AgentRole: "codex",
            AgentTaskId: taskId)
        {
            AgentPlugs = new AgentCardPlugsState(Expanded: true, Slots: [slot])
        };
    }

    [Fact]
    public async Task Resolve_UnionsProjectTeamAndAgentSkillsAdditivelyAndDeduplicates()
    {
        using var lib = await CreateLibraryAsync("proj-a", "shared-pt", "team-b", "shared-all", "agent-c");
        var desktop = Guid.NewGuid();

        var project = new WorkspaceZone
        {
            DesktopId = desktop,
            Bounds = new WorldRect { X = 0, Y = 0, W = 1000, H = 1000 },
            SkillIds = ["proj-a", "shared-pt", "shared-all"]
        };
        var team = new WorkspaceZone
        {
            DesktopId = desktop,
            AgentTaskId = "team-1",
            Bounds = new WorldRect { X = 50, Y = 50, W = 500, H = 500 },
            SkillIds = ["team-b", "SHARED-PT", "shared-all"]
        };
        var card = CreateAgentCard(desktop, "team-1", ["agent-c", "Shared-All"]);

        var resolved = SkillInheritanceResolver.Resolve(card, [project, team], lib);

        Assert.False(resolved.IgnoreProjectSkills);
        Assert.False(resolved.IgnoreTeamSkills);
        Assert.Empty(resolved.SuppressedProjectSkillIds);
        Assert.Empty(resolved.SuppressedTeamSkillIds);

        Assert.Equal(5, resolved.ActiveSkills.Count);
        Assert.Equal(SkillProvenance.Project, resolved.ActiveSkills.Single(s => s.Manifest.Id == "proj-a").Provenance);
        Assert.Equal(SkillProvenance.Project | SkillProvenance.Team, resolved.ActiveSkills.Single(s => s.Manifest.Id == "shared-pt").Provenance);
        Assert.Equal(SkillProvenance.Team, resolved.ActiveSkills.Single(s => s.Manifest.Id == "team-b").Provenance);
        Assert.Equal(SkillProvenance.Project | SkillProvenance.Team | SkillProvenance.Agent,
            resolved.ActiveSkills.Single(s => s.Manifest.Id == "shared-all").Provenance);
        Assert.Equal(SkillProvenance.Agent, resolved.ActiveSkills.Single(s => s.Manifest.Id == "agent-c").Provenance);
    }

    [Fact]
    public async Task Resolve_RespectsTeamLevelIgnoreProjectSkills()
    {
        using var lib = await CreateLibraryAsync("proj-only", "team-only", "agent-only");
        var desktop = Guid.NewGuid();

        var project = new WorkspaceZone
        {
            DesktopId = desktop,
            Bounds = new WorldRect { X = 0, Y = 0, W = 1000, H = 1000 },
            SkillIds = ["proj-only"]
        };
        var team = new WorkspaceZone
        {
            DesktopId = desktop,
            AgentTaskId = "team-1",
            Bounds = new WorldRect { X = 50, Y = 50, W = 500, H = 500 },
            SkillIds = ["team-only"],
            IgnoreProjectSkills = true
        };
        var card = CreateAgentCard(desktop, "team-1", ["agent-only"]);

        var resolved = SkillInheritanceResolver.Resolve(card, [project, team], lib);

        Assert.True(resolved.IgnoreProjectSkills);
        Assert.False(resolved.IgnoreTeamSkills);
        Assert.Equal(["proj-only"], resolved.SuppressedProjectSkillIds);
        Assert.Empty(resolved.SuppressedTeamSkillIds);
        Assert.Equal(["team-only", "agent-only"], resolved.ActiveSkills.Select(s => s.Manifest.Id).ToArray());
    }

    [Fact]
    public async Task Resolve_RespectsAgentLevelOptOutOfProjectTeamAndBoth()
    {
        using var lib = await CreateLibraryAsync("proj-1", "team-1", "agent-1");
        var desktop = Guid.NewGuid();

        var project = new WorkspaceZone
        {
            DesktopId = desktop,
            Bounds = new WorldRect { X = 0, Y = 0, W = 1000, H = 1000 },
            SkillIds = ["proj-1"]
        };
        var team = new WorkspaceZone
        {
            DesktopId = desktop,
            AgentTaskId = "mission-1",
            Bounds = new WorldRect { X = 50, Y = 50, W = 500, H = 500 },
            SkillIds = ["team-1"]
        };

        var ignoreProjCard = CreateAgentCard(desktop, "mission-1", ["agent-1"], ignoreProject: true, ignoreTeam: false);
        var resProj = SkillInheritanceResolver.Resolve(ignoreProjCard, [project, team], lib);
        Assert.True(resProj.IgnoreProjectSkills);
        Assert.False(resProj.IgnoreTeamSkills);
        Assert.Equal(["proj-1"], resProj.SuppressedProjectSkillIds);
        Assert.Equal(["team-1", "agent-1"], resProj.ActiveSkills.Select(s => s.Manifest.Id).ToArray());

        var ignoreTeamCard = CreateAgentCard(desktop, "mission-1", ["agent-1"], ignoreProject: false, ignoreTeam: true);
        var resTeam = SkillInheritanceResolver.Resolve(ignoreTeamCard, [project, team], lib);
        Assert.False(resTeam.IgnoreProjectSkills);
        Assert.True(resTeam.IgnoreTeamSkills);
        Assert.Equal(["team-1"], resTeam.SuppressedTeamSkillIds);
        Assert.Equal(["proj-1", "agent-1"], resTeam.ActiveSkills.Select(s => s.Manifest.Id).ToArray());

        var ignoreBothCard = CreateAgentCard(desktop, "mission-1", ["agent-1"], ignoreProject: true, ignoreTeam: true);
        var resBoth = SkillInheritanceResolver.Resolve(ignoreBothCard, [project, team], lib);
        Assert.True(resBoth.IgnoreProjectSkills);
        Assert.True(resBoth.IgnoreTeamSkills);
        Assert.Equal(["proj-1"], resBoth.SuppressedProjectSkillIds);
        Assert.Equal(["team-1"], resBoth.SuppressedTeamSkillIds);
        Assert.Equal(["agent-1"], resBoth.ActiveSkills.Select(s => s.Manifest.Id).ToArray());
    }

    [Fact]
    public async Task Resolve_SkipsMissingSkillsWithoutCrashing()
    {
        using var lib = await CreateLibraryAsync("valid-skill");
        var desktop = Guid.NewGuid();

        var project = new WorkspaceZone
        {
            DesktopId = desktop,
            Bounds = new WorldRect { X = 0, Y = 0, W = 1000, H = 1000 },
            SkillIds = ["missing-proj", "valid-skill"]
        };
        var card = CreateAgentCard(desktop, "", ["missing-agent"]);

        var resolved = SkillInheritanceResolver.Resolve(card, [project], lib);
        var single = Assert.Single(resolved.ActiveSkills);
        Assert.Equal("valid-skill", single.Manifest.Id);
    }

    [Fact]
    public void ZoneService_SetSkillsAndPersistenceRoundTripPreserveZoneSkillsAndOptOut()
    {
        var desktop = Guid.NewGuid();
        var doc = new WorkspaceDocument();
        var project = new WorkspaceZone
        {
            DesktopId = desktop,
            Name = "Project",
            Bounds = new WorldRect { X = 0, Y = 0, W = 1000, H = 1000 }
        };
        var mission = new WorkspaceZone
        {
            DesktopId = desktop,
            Name = "Team",
            AgentTaskId = "team-a",
            Bounds = new WorldRect { X = 50, Y = 50, W = 400, H = 400 }
        };
        doc.Zones.Add(project);
        doc.Zones.Add(mission);

        var service = new ZoneService(doc, () => desktop, () => true);
        Assert.True(service.SetSkills(project.Id, ["s1", "S1", " s2 "], ignoreProjectSkills: true));
        Assert.True(service.SetSkills(mission.Id, ["t1"], ignoreProjectSkills: true));

        var projView = service.Items.Single(z => z.Id == project.Id);
        Assert.Equal(["s1", "s2"], projView.SkillIds);
        Assert.False(projView.IgnoreProjectSkills);

        var teamView = service.Items.Single(z => z.Id == mission.Id);
        Assert.Equal(["t1"], teamView.SkillIds);
        Assert.True(teamView.IgnoreProjectSkills);

        var saved = WorkspacePersistence.SavedState(doc);
        var savedProj = saved.Zones.Single(z => z.Id == project.Id);
        var savedTeam = saved.Zones.Single(z => z.Id == mission.Id);
        Assert.Equal(["s1", "s2"], savedProj.SkillIds);
        Assert.False(savedProj.IgnoreProjectSkills);
        Assert.Equal(["t1"], savedTeam.SkillIds);
        Assert.True(savedTeam.IgnoreProjectSkills);
    }
}
