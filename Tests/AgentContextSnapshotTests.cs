using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentContextSnapshotTests
{
    private static readonly CanvasPoint Center = new(-240, 170);
    private static readonly AgentContextBounds Bounds = new(-240, 170, 55, 35);
    private static readonly DateTimeOffset CapturedAt = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void VersionOneRoundTripKeepsUnicodeAndOnlyTheContractFields()
    {
        var desktop = Guid.NewGuid();
        var note = new AgentContextNote(Guid.NewGuid(), "Grüße 🌸\nשלום", Bounds);
        var place = new AgentContextPlaceholder(Guid.NewGuid(), "Überblick", null, "https://example.com/", null, Bounds);
        var area = new AgentContextZone(Guid.NewGuid(), "Projekt", AgentContextZoneKind.Project, Bounds, null, [place.Id]);
        var link = new AgentContextLink(Guid.NewGuid(), note.Id, place.Id, "entsteht aus", ConnectorRouting.Orthogonal);
        var context = Snapshot(desktop) with { Notes = [note], Placeholders = [place], Zones = [area], Links = [link] };
        var card = WithContext(Owner(desktop), context);
        var bytes = AnnotationPersistence.SerializeWithinSizeLimit([card]);
        using var json = JsonDocument.Parse(bytes);
        Assert.Equal(1, json.RootElement.GetProperty("Version").GetInt32());
        var payload = json.RootElement.GetProperty("Items")[0].GetProperty("AgentPlugs").GetProperty("Slots")[0].GetProperty("FrozenContext");
        Assert.Equal(new[] { "version", "desktopId", "capturedAtUtc", "center", "radius", "notes", "placeholders", "zones", "links" },
            payload.EnumerateObject().Select(property => property.Name));
        Assert.Equal(new[] { "x", "y" }, payload.GetProperty("center").EnumerateObject().Select(property => property.Name));
        Assert.Equal(new[] { "x", "y", "width", "height" }, payload.GetProperty("notes")[0].GetProperty("bounds")
            .EnumerateObject().Select(property => property.Name));
        Assert.Equal(note.Text, payload.GetProperty("notes")[0].GetProperty("text").GetString());
        Assert.False(payload.GetProperty("placeholders")[0].TryGetProperty("name", out _));
        Assert.False(payload.GetProperty("placeholders")[0].TryGetProperty("path", out _));
        Assert.Equal("project", payload.GetProperty("zones")[0].GetProperty("kind").GetString());
        var roundTrip = JsonSerializer.Deserialize<AgentContextSnapshot>(payload)!;
        Assert.Equal(context, roundTrip);
        Assert.Equal(context.GetHashCode(), roundTrip.GetHashCode());
        var withNull = JsonNode.Parse(payload.GetRawText())!;
        withNull["placeholders"]![0]!["name"] = null;
        withNull["zones"]![0]!["parentId"] = null;
        Assert.Equal(context, withNull.Deserialize<AgentContextSnapshot>());
        withNull["zones"]![0]!["kind"] = 0;
        Assert.Throws<JsonException>(() => withNull.Deserialize<AgentContextSnapshot>());
        Assert.Equal(context, JsonSerializer.Deserialize<AgentContextSnapshot>(JsonSerializer.Serialize(context)));
    }

    [Fact]
    public void EmptyArraysAndLegacyRadiusRoundTripThroughStore()
    {
        var desktop = Guid.NewGuid();
        var folder = Directory.CreateTempSubdirectory("canvas-context-snapshot-");
        try
        {
            var path = Path.Combine(folder.FullName, "annotations.json");
            var item = Owner(desktop);
            var store = new AnnotationPersistence(path);
            store.Document.Put(item);
            Assert.True(store.Save());
            var saved = Slot(Assert.Single(new AnnotationPersistence(path).Document.Items));
            Assert.Equal(Slot(item), saved);
            Assert.Equal(15_000, saved.ContextRadius);
            Assert.DoesNotContain("FrozenContext", File.ReadAllText(path));

            var snapshot = Snapshot(desktop);
            Assert.True(store.Document.Update(WithContext(item, snapshot)));
            Assert.True(store.Save());
            Assert.Equal(snapshot, Slot(Assert.Single(new AnnotationPersistence(path).Document.Items)).FrozenContext);
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(snapshot));
            foreach (var array in new[] { "notes", "placeholders", "zones", "links" })
                Assert.Equal(0, json.RootElement.GetProperty(array).GetArrayLength());
            var withoutCenter = JsonNode.Parse(json.RootElement.GetRawText())!.AsObject();
            withoutCenter.Remove("center");
            Assert.Throws<JsonException>(() => withoutCenter.Deserialize<AgentContextSnapshot>());

            var malformed = WithContext(item, snapshot with { Version = 2 });
            File.WriteAllBytes(path, AnnotationPersistence.SerializeWithinSizeLimit([malformed]));
            var recovered = new AnnotationPersistence(path);
            Assert.Contains("Recovered", recovered.Status);
            Assert.Equal(saved, Slot(Assert.Single(recovered.Document.Items)));
            Assert.Single(folder.GetFiles("*.corrupt-*"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void SnapshotDefensivelyCopiesAndSortsEntriesAndMemberIds()
    {
        var desktop = Guid.NewGuid();
        var first = new AgentContextNote(new Guid(1, 0, 0, new byte[8]), "First", Bounds);
        var second = new AgentContextNote(new Guid(2, 0, 0, new byte[8]), "Second", Bounds);
        var notes = new[] { second, first };
        var members = new[] { second.Id, first.Id };
        var zone = new AgentContextZone(Guid.NewGuid(), "Area", AgentContextZoneKind.Mission, Bounds, null,
            ImmutableCollectionsMarshal.AsImmutableArray(members));
        var zones = new[] { zone };
        var snapshot = Snapshot(desktop) with
        {
            Notes = ImmutableCollectionsMarshal.AsImmutableArray(notes),
            Zones = ImmutableCollectionsMarshal.AsImmutableArray(zones)
        };
        notes[1] = first with { Text = "Edited" };
        members[1] = Guid.Empty;
        zones[0] = zone with { Name = "Edited" };
        Assert.Equal(new[] { first, second }, snapshot.Notes);
        Assert.Equal(zone, Assert.Single(snapshot.Zones));
        Assert.Equal(new[] { first.Id, second.Id }, snapshot.Zones[0].MemberIds);
        AnnotationDocument.Validate([WithContext(Owner(desktop), snapshot)]);
    }

    [Fact]
    public void DocumentRejectsMismatchedAndMalformedSnapshots()
    {
        var desktop = Guid.NewGuid();
        var card = Owner(desktop);
        var valid = Snapshot(desktop);
        var node = new AgentContextNote(Guid.NewGuid(), "A", Bounds);
        var other = Guid.NewGuid();
        var zone = new AgentContextZone(Guid.NewGuid(), "Area", AgentContextZoneKind.Project, Bounds, null, []);
        foreach (var bad in new[]
        {
            valid with { DesktopId = other }, valid with { Radius = 8001 }, valid with { Version = 0 },
            valid with { Center = new(double.NaN, 1) }, valid with { CapturedAtUtc = CapturedAt.ToOffset(TimeSpan.FromHours(1)) },
            valid with { Notes = [node, node] },
            valid with { Notes = [node with { Bounds = new(0, 1, -1, 3) }] },
            valid with { Notes = [node], Placeholders = [new(node.Id, "Same ID", null, null, null, Bounds)] },
            valid with { Zones = [zone with { ParentId = other }] },
            valid with { Zones = [zone with { MemberIds = [other] }] },
            valid with { Notes = [node], Links = [new(Guid.NewGuid(), node.Id, other, "", ConnectorRouting.Straight)] }
        })
            Assert.Throws<ArgumentException>(() => new AnnotationDocument([WithContext(card, bad)]));

        var stored = WithContext(card, valid);
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([WithSlot(stored, Slot(stored) with { Kind = AgentPlugKind.Rules })]));
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([WithSlot(stored, Slot(stored) with { ContextCenter = default(CanvasPoint) })]));
        Assert.Throws<ArgumentException>(() => new AnnotationDocument([WithSlot(stored, Slot(stored) with { ContextRadius = null })]));
    }

    [Fact]
    public void OversizeCandidateLeavesPreviousSlotAndRevisionAndUndoRedoRestoreTheFullSlot()
    {
        var desktop = Guid.NewGuid();
        var original = Owner(desktop);
        var document = new AnnotationDocument([original]);
        var controller = AgentPlugStateTests.Controller(document, desktop);
        var key = new AgentCableKey(original.Id, AgentPlugKind.Context);
        var captured = Snapshot(desktop);
        Assert.True(controller.TryCommitFrozenContext(key, Slot(original), captured));
        var first = Assert.Single(document.Items);
        Assert.Equal(1, document.Revision);
        var large = captured with { Notes = [new(Guid.NewGuid(), new string('x', 16 * 1024 * 1024), Bounds)] };
        Assert.Throws<InvalidDataException>(() => controller.TryCommitFrozenContext(key, Slot(first), large));
        Assert.Equal(1, document.Revision);
        Assert.Equal(first, Assert.Single(document.Items));
        Assert.False(controller.TryCommitFrozenContext(key, Slot(original), captured));
        Assert.True(document.Undo(desktop));
        Assert.Equal(Slot(original), Slot(Assert.Single(document.Items)));
        Assert.True(document.Undo(desktop, redo: true));
        Assert.Equal(Slot(first), Slot(Assert.Single(document.Items)));
    }

    private static AgentContextSnapshot Snapshot(Guid desktop) =>
        new(1, desktop, CapturedAt, new(Center), 600, [], [], [], []);

    private static CanvasAnnotation Owner(Guid desktop) => WithSlot(AgentPlugStateTests.Card(desktop, 0, 0, 350, 160),
        new(AgentPlugKind.Context, true, new(420, 100), ContextCenter: new(50, 60), ContextRadius: 15_000));

    private static CanvasAnnotation WithContext(CanvasAnnotation owner, AgentContextSnapshot snapshot) => WithSlot(owner,
        Slot(owner) with { ContextCenter = snapshot.Center.ToCanvasPoint(), ContextRadius = snapshot.Radius, FrozenContext = snapshot });

    private static CanvasAnnotation WithSlot(CanvasAnnotation owner, AgentPlugSlotState slot) =>
        owner with { AgentPlugs = new(true, [slot]) };

    private static AgentPlugSlotState Slot(CanvasAnnotation owner) => Assert.Single(owner.AgentPlugs!.Slots!.Value);
}
