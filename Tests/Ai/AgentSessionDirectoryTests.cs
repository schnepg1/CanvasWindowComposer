using System;
using System.Linq;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public class AgentSessionDirectoryTests
{
    private static HerdrSessions.Terminal Session(string address, string name, string? cwd,
        string agent = "codex", string state = "live", string? status = "idle")
        => new(address, state, status, cwd)
        {
            Name = name,
            CardId = AgentSessionDirectoryBuilder.ParseCardName(name),
            AgentExecutable = agent
        };

    private static AgentSessionCardLocation CardLocation(Guid id, string title, Guid desktop,
        bool inInventory = false, string? folder = null, string role = "codex", string roleText = "")
        => new(id, title, desktop, inInventory, folder, role, roleText);

    private static CanvasAnnotation AnnotationCard(Guid desktop, string taskId, double x, double y)
        => new(Guid.NewGuid(), desktop, AnnotationKind.Text, new(x, y), new(x + 280, y + 140),
            Text: "Codex", AgentTaskId: taskId, AgentRole: "codex");

    [Fact]
    public void GroupsLiveSessionsByProjectAndSortsGroupsAndRows()
    {
        var desktop = Guid.NewGuid();
        var zeta = Guid.NewGuid();
        var alpha = Guid.NewGuid();
        var cards = new[]
        {
            CardLocation(zeta, "Zeta writer", desktop),
            CardLocation(alpha, "Alpha writer", desktop)
        };
        var sessions = new[]
        {
            Session("t7", zeta.ToString("N"), @"C:\work\Zeta"),
            Session("t3", alpha.ToString("N"), @"C:\work\Alpha"),
            Session("t1", "architect", @"C:\work\Alpha", agent: "codex"),
            Session("t9", "finished", @"C:\work\Zeta", state: "finished")
        };

        var directory = AgentSessionDirectoryBuilder.Build(sessions, desktop, cards);

        Assert.Equal(3, directory.TotalCount);
        Assert.Equal(2, directory.ProjectCount);
        Assert.Equal(["Alpha", "Zeta"], directory.Projects.Select(p => p.Name));
        Assert.Equal(["Alpha writer", "architect"], directory.Projects[0].Sessions.Select(s => s.Title));
        Assert.Equal(@"C:\work\Alpha", directory.Projects[0].Folder);
    }

    [Fact]
    public void ClassifiesCanvasBackedSessionsByCardLocation()
    {
        var desktop = Guid.NewGuid();
        var linked = Guid.NewGuid();
        var otherDesktop = Guid.NewGuid();
        var inBackpack = Guid.NewGuid();
        var orphaned = Guid.NewGuid();
        var cards = new[]
        {
            CardLocation(linked, "Linked card", desktop),
            CardLocation(otherDesktop, "Elsewhere", Guid.NewGuid()),
            CardLocation(inBackpack, "Carried card", desktop, inInventory: true)
        };
        var sessions = new[]
        {
            Session("t1", linked.ToString("N"), @"C:\repo"),
            Session("t2", otherDesktop.ToString("N"), @"C:\repo"),
            Session("t3", inBackpack.ToString("N"), @"C:\repo"),
            Session("t4", orphaned.ToString("N"), @"C:\repo"),
            Session("t5", "architect", @"C:\repo")
        };

        var directory = AgentSessionDirectoryBuilder.Build(sessions, desktop, cards);
        var entries = directory.Projects.Single().Sessions.ToDictionary(e => e.Address);

        Assert.Equal(AgentSessionLinkState.Linked, entries["t1"].Link);
        Assert.Equal(AgentSessionLinkState.OtherDesktop, entries["t2"].Link);
        Assert.Equal(AgentSessionLinkState.InBackpack, entries["t3"].Link);
        Assert.Equal(AgentSessionLinkState.Orphaned, entries["t4"].Link);
        Assert.Equal(AgentSessionLinkState.External, entries["t5"].Link);
        Assert.True(entries["t1"].CanFly);
        Assert.All(entries.Values.Where(e => e.Address != "t1"), entry => Assert.False(entry.CanFly));
        Assert.Equal("Linked card", entries["t1"].Title);
        Assert.Equal("architect", entries["t5"].Title);
        Assert.Equal(1, directory.OrphanedCount);
    }

    [Fact]
    public void FallsBackToTheCardWorkingFolderWhenHerdrReportsNoCwd()
    {
        var desktop = Guid.NewGuid();
        var card = Guid.NewGuid();
        var cards = new[] { CardLocation(card, "Card", desktop, folder: @"C:\work\Canvas") };

        var directory = AgentSessionDirectoryBuilder.Build(
            [Session("t1", card.ToString("N"), cwd: null)], desktop, cards);

        var project = Assert.Single(directory.Projects);
        Assert.Equal("Canvas", project.Name);
        Assert.Equal(@"C:\work\Canvas", project.Folder);
    }

    [Fact]
    public void SessionsWithoutAProjectLandInANamedFallbackGroup()
    {
        var directory = AgentSessionDirectoryBuilder.Build(
            [Session("t1", "shell", cwd: null, agent: "powershell.exe")], Guid.NewGuid(), []);

        var project = Assert.Single(directory.Projects);
        Assert.Equal("No project folder", project.Name);
        Assert.Equal("powershell", Assert.Single(project.Sessions).AgentLabel);
    }

    [Theory]
    [InlineData(@"C:\work\Canvas", "Canvas")]
    [InlineData(@"C:\work\Canvas\", "Canvas")]
    [InlineData(null, "No project folder")]
    [InlineData("", "No project folder")]
    public void ProjectNameUsesTheLastFolderSegment(string? folder, string expected)
        => Assert.Equal(expected, AgentSessionDirectoryBuilder.ProjectNameFor(folder));

    [Fact]
    public void DuplicateTerminalRecordsCollapseToTheFirstLiveSession()
    {
        var directory = AgentSessionDirectoryBuilder.Build(
            [Session("t1", "one", @"C:\repo"), Session("T1", "two", @"C:\repo")], Guid.NewGuid(), []);

        var session = Assert.Single(Assert.Single(directory.Projects).Sessions);
        Assert.Equal("one", session.Title);
    }

    [Fact]
    public void AgentCardsWithoutSessionsAreListedGroupedAndFlyable()
    {
        var desktop = Guid.NewGuid();
        var here = Guid.NewGuid();
        var elsewhere = Guid.NewGuid();
        var cards = new[]
        {
            CardLocation(here, "Planner", desktop, folder: @"C:\work\Canvas", roleText: "Owns the launch plan"),
            CardLocation(elsewhere, "Reviewer", Guid.NewGuid(), folder: @"C:\work\Canvas")
        };

        var directory = AgentSessionDirectoryBuilder.Build([], desktop, cards);

        var project = Assert.Single(directory.Projects);
        Assert.Equal("Canvas", project.Name);
        Assert.Equal(["Planner", "Reviewer"], project.Sessions.Select(s => s.Title));
        var planner = project.Sessions[0];
        Assert.False(planner.HasSession);
        Assert.Equal(AgentSessionLinkState.Linked, planner.Link);
        Assert.True(planner.CanFly);
        Assert.Equal("Owns the launch plan", planner.RoleText);
        Assert.Equal(AgentSessionLinkState.OtherDesktop, project.Sessions[1].Link);
        Assert.False(project.Sessions[1].CanFly);
        Assert.Equal(0, directory.SessionCount);
        Assert.Equal(2, directory.TotalCount);
    }

    [Fact]
    public void LiveSessionsMergeIntoTheirCardRow()
    {
        var desktop = Guid.NewGuid();
        var card = Guid.NewGuid();
        var cards = new[] { CardLocation(card, "Planner", desktop, folder: @"C:\work\Canvas", role: "claude") };

        var directory = AgentSessionDirectoryBuilder.Build(
            [Session("t1", card.ToString("N"), @"C:\work\Canvas")], desktop, cards);

        var entry = Assert.Single(Assert.Single(directory.Projects).Sessions);
        Assert.True(entry.HasSession);
        Assert.Equal("t1", entry.Address);
        Assert.Equal("Planner", entry.Title);
        Assert.Equal(HerdrSessions.FindAgent("claude").DisplayName, entry.AgentLabel);
        Assert.Equal(1, directory.SessionCount);
        Assert.Equal(1, directory.TotalCount);
    }

    [Fact]
    public void SessionsWhoseCardIsGoneStayOrphanedBesideListedCards()
    {
        var desktop = Guid.NewGuid();
        var listed = Guid.NewGuid();
        var gone = Guid.NewGuid();
        var cards = new[] { CardLocation(listed, "Planner", desktop, folder: @"C:\repo") };

        var directory = AgentSessionDirectoryBuilder.Build(
            [Session("t1", gone.ToString("N"), @"C:\repo"), Session("t2", listed.ToString("N"), @"C:\repo")],
            desktop, cards);

        var entries = Assert.Single(directory.Projects).Sessions;
        var orphan = Assert.Single(entries, entry => entry.Link == AgentSessionLinkState.Orphaned);
        var planned = Assert.Single(entries, entry => entry.Title == "Planner");
        Assert.False(orphan.CanFly);
        Assert.True(planned.HasSession);
        Assert.Equal(1, directory.OrphanedCount);
        Assert.Equal(2, directory.TotalCount);
    }

    [Fact]
    public void CardsResolveTheirProjectAreaAndExplicitFolderForGrouping()
    {
        var desktop = Guid.NewGuid();
        var inherited = AnnotationCard(desktop, "task-in", 20, 20);
        var overridden = AnnotationCard(desktop, "task-override", 420, 60) with
        {
            AgentWorkingFolder = @"C:\work\Override"
        };
        var outside = AnnotationCard(desktop, "task-out", 900, 60);
        var document = new AnnotationDocument([inherited, overridden, outside]);
        var zones = new[]
        {
            new WorkspaceZone
            {
                DesktopId = desktop,
                Bounds = new() { X = 0, Y = 0, W = 800, H = 600 },
                ProjectFolderPath = @"C:\work\Canvas"
            }
        };

        var cards = AgentSessionDirectoryBuilder.Cards(document.Items, zones, document)
            .ToDictionary(card => card.CardId);

        Assert.Equal(@"C:\work\Canvas", cards[inherited.Id].WorkingFolder);
        Assert.Equal(@"C:\work\Override", cards[overridden.Id].WorkingFolder);
        Assert.Null(cards[outside.Id].WorkingFolder);

        var directory = AgentSessionDirectoryBuilder.Build([], desktop,
            [cards[inherited.Id], cards[overridden.Id], cards[outside.Id]]);

        Assert.Equal(["Canvas", "No project folder", "Override"], directory.Projects.Select(p => p.Name));
    }
}
