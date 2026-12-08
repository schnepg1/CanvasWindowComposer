using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentContextExtractorTests
{
    private readonly Guid _desktop = Guid.NewGuid();
    private static readonly CanvasPoint Center = new(-300, -300);
    private const double Radius = 120;

    [Fact]
    public void GeneratedAgentOutputIsNotImplicitContext()
    {
        var note = Note(-300, -300, "reply") with { AgentOutputOwnerId = Guid.NewGuid() };
        var ordinary = Note(-300, -300, "user note");
        var capture = Capture([new(note, false), new(ordinary, false)], [], []);
        Assert.Equal(ordinary.Id, Assert.Single(capture.Notes).Id);
    }

    [Fact]
    public void CaptureFindsIntersectionsAndBuildsOnlyTheVisibleStoredSubgraph()
    {
        var tangent = Note(-180, -310, "tangent");
        var intersecting = Note(-450, -315, "background") with { InBackground = true };
        var outside = Note(-179.99, -300, "outside");
        var diagonal = Note(-210, -210, "in the bounding square only");
        var docked = Note(-300, -300, "on the tray");
        var inventory = Note(-300, -300, "stored") with { InInventory = true };
        var otherDesktop = Note(-300, -300, "different desktop") with { DesktopId = Guid.NewGuid() };
        var agent = AgentPlugStateTests.Card(_desktop, -300, -300, 300, 180);
        var website = Place(4, -240, -320) with { WebUrl = "https://stored.example/path", Target = "https://older.example/", Name = "Docs" };
        var urlTarget = Place(3, -240, -330) with { Target = "http://target.example/" };
        var file = Place(2, -220, -310) with { Target = @"C:\Notes\file.txt" };
        var app = Place(1, -300, -300);
        var pinned = Place(6, -300, -300) with { PinnedToScreen = true };
        var storedPlace = Place(8, -300, -300) with { InInventory = true };
        var remotePlace = Place(9, -300, -300) with { DesktopId = otherDesktop.DesktopId };
        var parent = Zone(13, AgentContextZoneKind.Project, new(-20_000_000, -600, 20_000_000, 600));
        var child = Zone(12, AgentContextZoneKind.Mission, new(-400, -350, 120, 140)) with
        {
            ParentId = parent.Id, MemberIds = [outside.Id, website.Id, pinned.Id, tangent.Id, docked.Id, website.Id]
        };
        var offscreenZone = Zone(14, AgentContextZoneKind.Project, new(200, 200, 100, 100));
        var temporary = Zone(11, AgentContextZoneKind.Temporary, new(-275, -200, 48, 40)) with { ParentId = offscreenZone.Id };
        var storedZone = Zone(15, AgentContextZoneKind.Project, new(-325, -325, 150, 150));
        var validLink = Link(tangent.Id, website.Id);
        var zoneLink = Link(child.Id, temporary.Id);

        AgentContextAnnotationSource[] sources =
        [
            new(tangent, false), new(intersecting, false), new(outside, false), new(diagonal, false),
            new(docked, true), new(inventory, false), new(otherDesktop, false), new(agent, false),
            new(validLink, false), new(zoneLink, false), new(Link(tangent.Id, outside.Id), false),
            new(Link(tangent.Id, null), false), new(Link(tangent.Id, docked.Id), true),
            new(Link(tangent.Id, website.Id) with { TargetEphemeral = true }, false),
            new(Link(tangent.Id, website.Id) with { InInventory = true }, false)
        ];
        AgentContextPlaceholderSource[] places = [website, urlTarget, file, app, pinned, storedPlace, remotePlace];
        AgentContextZoneSource[] zones =
        [
            new(_desktop, parent), new(_desktop, child), new(_desktop, temporary),
            new(_desktop, offscreenZone), new(_desktop, storedZone, true), new(otherDesktop.DesktopId, storedZone)
        ];
        var capture = Capture(sources, places, zones);

        Assert.Equal(new[] { tangent.Id, intersecting.Id }.Order(), capture.Notes.Select(note => note.Id));
        Assert.Equal(new[] { app.Id, file.Id, urlTarget.Id, website.Id }, capture.Placeholders.Select(item => item.Id));
        Assert.Equal((app.Title, null, null, app.ExecutablePath), Fields(capture.Placeholders[0]));
        Assert.Equal((file.Title, null, null, file.Target), Fields(capture.Placeholders[1]));
        Assert.Equal((urlTarget.Title, null, urlTarget.Target, null), Fields(capture.Placeholders[2]));
        Assert.Equal((website.Title, website.Name, website.WebUrl, null), Fields(capture.Placeholders[3]));
        Assert.Equal(new[] { temporary.Id, child.Id, parent.Id }, capture.Zones.Select(zone => zone.Id));
        Assert.Null(capture.Zones[0].ParentId);
        Assert.Equal(parent.Id, capture.Zones[1].ParentId);
        Assert.Equal(new[] { tangent.Id, website.Id }.Order(), capture.Zones[1].MemberIds);
        Assert.Equal(new[] { validLink.Id, zoneLink.Id }.Order(), capture.Links.Select(link => link.Id));
        Assert.All(capture.Links, link =>
        {
            Assert.Equal("Stored description", link.Description);
            Assert.Equal(ConnectorRouting.Straight, link.Routing);
        });
        sources[0] = new(tangent with { Text = "changed" }, false);
        places[0] = website with { WebUrl = "https://changed.example/" };
        zones[1] = new(_desktop, child with { MemberIds = [] });
        Assert.Equal(tangent.Text, capture.Notes.Single(note => note.Id == tangent.Id).Text);
        Assert.Equal(website.WebUrl, capture.Placeholders[3].Url);
        Assert.Equal(2, capture.Zones[1].MemberIds.Length);
    }

    [Fact]
    public void CaptureOmitsAnInventoryParentAndKeepsTheIncludedGrandparent()
    {
        WorkspaceZone NestedZone(int id, double halfWidth) => new()
        {
            Id = Id(id), DesktopId = _desktop, Name = $"Zone {id}",
            Bounds = new WorldRect { X = Center.X - halfWidth, Y = Center.Y - halfWidth, W = 2 * halfWidth, H = 2 * halfWidth }
        };

        var grandparent = NestedZone(1, 110);
        var parent = NestedZone(2, 70);
        var child = NestedZone(3, 30);
        WorkspaceZone[] zones = [grandparent, parent, child];
        var allVisible = Capture([], [], OverviewManager.CaptureAgentContextZones(_desktop, zones));
        Assert.Equal(parent.Id, allVisible.Zones.Single(zone => zone.Id == child.Id).ParentId);

        parent.InInventory = true;
        var captured = Capture([], [], OverviewManager.CaptureAgentContextZones(_desktop, zones));
        Assert.Equal(new[] { grandparent.Id, child.Id }, captured.Zones.Select(zone => zone.Id));
        Assert.Null(captured.Zones.Single(zone => zone.Id == child.Id).ParentId);
    }

    [Fact]
    public void AmbiguousNodeIdFailsCaptureAndEmptySelectionSucceeds()
    {
        var duplicate = Note(-300, -300, "note");
        var place = Place(1, -300, -300) with { Id = duplicate.Id };
        Assert.Throws<ArgumentException>(() => Capture([new(duplicate, false)], [place], []));
        Assert.Throws<ArgumentException>(() => Capture([new(duplicate, false)], [place with { Bounds = new(300, 300, 30, 30) }], []));
        var empty = Capture([new(Note(300, 300, "outside"), false)], [], []);
        Assert.Empty(empty.Notes);
        Assert.Empty(empty.Placeholders);
        Assert.Empty(empty.Zones);
        Assert.Empty(empty.Links);
    }

    private AgentContextSnapshot Capture(AgentContextAnnotationSource[] notes,
        AgentContextPlaceholderSource[] places, AgentContextZoneSource[] zones) =>
        AgentContextExtractor.Capture(_desktop, DateTimeOffset.UtcNow, Center, Radius, notes, places, zones);

    private CanvasAnnotation Note(double x, double y, string text) =>
        new(Guid.NewGuid(), _desktop, AnnotationKind.Text, new(x, y), new(x + 45, y + 30), Text: text);

    private CanvasAnnotation Link(Guid source, Guid? target) =>
        new(Guid.NewGuid(), _desktop, AnnotationKind.Arrow, new(-320, -310), new(-240, -280),
            Text: "Stored description", SourceId: source, TargetId: target, Routing: ConnectorRouting.Straight);

    private AgentContextPlaceholderSource Place(int id, double x, double y) =>
        new(Id(id), _desktop, $"Title {id}", null, null, null, @"C:\Apps\app.exe", new(x, y, 30, 30));

    private static AgentContextZone Zone(int id, AgentContextZoneKind kind, AgentContextBounds bounds) =>
        new(Id(id), $"Zone {id}", kind, bounds, null, []);

    private static Guid Id(int id) => new(id, 0, 0, new byte[8]);

    private static (string Title, string? Name, string? Url, string? Path) Fields(AgentContextPlaceholder item) =>
        (item.Title, item.Name, item.Url, item.Path);
}
