using System.Text.Json;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentPlugStateTests
{
    [Fact]
    public void LegacyCardTogglesInOnePersistedUndoableEdit()
    {
        var card = JsonSerializer.Deserialize<CanvasAnnotation>(JsonSerializer.Serialize(Card(Guid.NewGuid())))!;
        Assert.Null(card.AgentPlugs);
        Assert.DoesNotContain("AgentPlugs", JsonSerializer.Serialize(card));
        var document = new AnnotationDocument([card]);
        var controller = Controller(document, card.DesktopId);
        int changed = 0;
        document.Changed += () => changed++;

        Assert.False(controller.SetPlugsExpanded(card.Id, false));
        Assert.True(controller.SetPlugsExpanded(card.Id, true));
        Assert.False(controller.SetPlugsExpanded(card.Id, true));
        Assert.Equal(1, changed);
        Assert.Equal(1, document.Revision);
        var saved = JsonSerializer.Deserialize<CanvasAnnotation>(JsonSerializer.Serialize(Assert.Single(document.Items)));
        Assert.True(saved!.AgentPlugs!.Expanded);

        Assert.True(document.Undo(card.DesktopId));
        Assert.Null(Assert.Single(document.Items).AgentPlugs);
        Assert.False(document.Undo(card.DesktopId));
        Assert.True(document.Undo(card.DesktopId, redo: true));
        Assert.True(Assert.Single(document.Items).AgentPlugs!.Expanded);
    }

    [Fact]
    public void VersionOneFileSavesACompactCardClosedWithItsSlotData()
    {
        var folder = Directory.CreateTempSubdirectory("canvas-compact-agent-plugs-");
        try
        {
            var path = Path.Combine(folder.FullName, "annotations.json");
            var note = AgentPlugDockingDocumentTests.Note(Guid.NewGuid());
            var slots = new[]
            {
                new AgentPlugSlotState(AgentPlugKind.Context, true, new(3, 4), note.Id, new(5, 6), 90),
                new AgentPlugSlotState(AgentPlugKind.KnowledgeBrain, false, new(-8, 12), SelectedBrainId: "project")
            };
            var compact = Card(note.DesktopId, height: 60) with
            {
                AgentPlugs = new(true, [.. slots])
            };
            File.WriteAllText(path, JsonSerializer.Serialize(new AnnotationPersistence.FileDocument { Items = [compact, note] }));

            var persistence = new AnnotationPersistence(path);
            var expected = compact with { AgentPlugs = compact.AgentPlugs with { Expanded = false } };
            Assert.Equal(new[] { expected, note }, persistence.Document.Items);
            Assert.True(persistence.Save());

            // Inspect the file before reloading it, since loading would normalize an open value again.
            var saved = JsonSerializer.Deserialize<AnnotationPersistence.FileDocument>(File.ReadAllText(path))!;
            Assert.Equal(1, saved.Version);
            Assert.Equal(new[] { expected, note }, saved.Items);
            Assert.Equal(new[] { expected, note }, new AnnotationPersistence(path).Document.Items);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void ToggleRejectsCardsOutsideTheCurrentQueryAndThePill()
    {
        var desktop = Guid.NewGuid();
        var other = Card(Guid.NewGuid());
        var compact = Card(desktop, height: 60);
        var justAbove = Card(desktop, height: 60.1);
        var inventory = Card(desktop) with { InInventory = true };
        var document = new AnnotationDocument([other, compact, justAbove, inventory]);
        var controller = Controller(document, desktop);
        foreach (var id in new[] { other.Id, compact.Id, inventory.Id, Guid.NewGuid() })
            Assert.False(controller.SetPlugsExpanded(id, true));
        Assert.Equal(0, document.Revision);
        Assert.True(controller.SetPlugsExpanded(justAbove.Id, true));
    }

    [Theory]
    [InlineData("load")]
    [InlineData("put")]
    [InlineData("update")]
    [InlineData("batch")]
    [InlineData("derived")]
    public void CompactCardAlwaysClosesAndKeepsItsSlots(string path)
    {
        var note = AgentPlugDockingDocumentTests.Note(Guid.NewGuid());
        var slot = new AgentPlugSlotState(AgentPlugKind.Context, true, new(3, 4), note.Id, new(5, 6), 90);
        var full = Card(note.DesktopId) with { AgentPlugs = new(true, [slot]) };
        var pill = full with { B = new(full.B.X, full.A.Y + 60) };
        var document = new AnnotationDocument([path == "load" ? pill : full, note]);
        switch (path)
        {
            case "put": document.Put(pill); break;
            case "update": Assert.True(document.Update(pill)); break;
            case "batch": Assert.True(document.ApplyBatch(0, full.DesktopId, [pill])); break;
            case "derived": Assert.True(document.ApplyDerivedChange(full.DesktopId, [pill])); break;
        }

        Assert.Equal(60, document.Items[0].Bounds.Height);
        Assert.Equal(full.AgentPlugs with { Expanded = false }, document.Items[0].AgentPlugs);
        var revision = document.Revision;
        document.Put(pill);
        Assert.False(document.Update(pill));
        Assert.False(document.ApplyBatch(revision, full.DesktopId, [pill]));
        Assert.False(document.ApplyDerivedChange(full.DesktopId, [pill]));
        Assert.Equal(revision, document.Revision);
    }

    [Fact]
    public void CollapseClosesTerminalBeforeRecordingResizeAndUndoRestoresOpenCard()
    {
        var card = Card(Guid.NewGuid()) with { AgentPlugs = new(true) };
        var document = new AnnotationDocument([card]);
        var controller = Controller(document, card.DesktopId);
        bool terminalClosed = false;
        Assert.True(controller.CollapseAgentCard(card.Id, () =>
        {
            Assert.Equal(card, Assert.Single(document.Items));
            terminalClosed = true;
        }));
        Assert.True(terminalClosed);
        Assert.Equal(1, document.Revision);
        Assert.False(Assert.Single(document.Items).AgentPlugs!.Expanded);
        Assert.True(document.Undo(card.DesktopId));
        Assert.Equal(card, Assert.Single(document.Items));
        Assert.True(document.Undo(card.DesktopId, redo: true));
        Assert.True(controller.ExpandAgentCard(card.Id));
        Assert.False(Assert.Single(document.Items).AgentPlugs!.Expanded);
    }

    [Fact]
    public void SkillsSlotRoundTripsJsonAndPreservesValueEquality()
    {
        var slotA = new AgentPlugSlotState(
            AgentPlugKind.Skills,
            Deployed: true,
            RelativeOffset: new(12, 34),
            SelectedSkillIds: ["architect-planning", "code-reviewer"],
            IgnoreProjectSkills: true,
            IgnoreTeamSkills: false);

        var slotB = new AgentPlugSlotState(
            AgentPlugKind.Skills,
            Deployed: true,
            RelativeOffset: new(12, 34),
            SelectedSkillIds: ["ARCHITECT-PLANNING", "code-reviewer"],
            IgnoreProjectSkills: true,
            IgnoreTeamSkills: false);

        var slotC = slotA with { SelectedSkillIds = ["architect-planning"] };

        Assert.Equal(slotA, slotB);
        Assert.Equal(slotA.GetHashCode(), slotB.GetHashCode());
        Assert.NotEqual(slotA, slotC);

        var card = Card(Guid.NewGuid()) with { AgentPlugs = new(true, [slotA]) };
        string json = JsonSerializer.Serialize(card);
        var roundTripped = JsonSerializer.Deserialize<CanvasAnnotation>(json)!;
        Assert.Equal(card.AgentPlugs, roundTripped.AgentPlugs);
        var restoredSlot = Assert.Single(roundTripped.AgentPlugs!.Slots!.Value);
        Assert.Equal(AgentPlugKind.Skills, restoredSlot.Kind);
        Assert.True(restoredSlot.IgnoreProjectSkills);
        Assert.False(restoredSlot.IgnoreTeamSkills);
        Assert.Equal(new[] { "architect-planning", "code-reviewer" }, restoredSlot.SelectedSkillIds!.Value);
    }

    [Fact]
    public void FiveSocketAnimationFansAllSocketsAndNonOverlappingLayout()
    {
        Assert.Equal(5, AgentCardLayout.PlugSockets.Count);
        var minLayout = new AgentCardLayout(new System.Windows.Rect(0, 0, 160, 140));
        var brainRect = minLayout.SocketRect(AgentCardLayout.PlugSockets[(int)AgentPlugKind.KnowledgeBrain], 1);
        var skillsRect = minLayout.SocketRect(AgentCardLayout.PlugSockets[(int)AgentPlugKind.Skills], 1);
        Assert.False(brainRect.IntersectsWith(skillsRect));

        var anim = new AgentPlugAnimationState(expanded: false);
        Assert.Equal(0, anim.Sample(0).Socket(AgentPlugKind.Skills));

        anim.Retarget(expanded: true, now: 100, animate: true);
        Assert.True(anim.IsAnimating(150));
        var mid = anim.Sample(280);
        Assert.InRange(mid.Socket(AgentPlugKind.Skills), 0.01, 1.12);

        var settled = anim.Sample(1000);
        Assert.False(settled.IsAnimating);
        foreach (AgentPlugKind kind in Enum.GetValues<AgentPlugKind>())
            Assert.Equal(1, settled.Socket(kind));
    }

    [Fact]
    public void SkillsControllerUpdatesAndRejectsTextNoteDocking()
    {
        var desktop = Guid.NewGuid();
        var card = Card(desktop) with
        {
            AgentPlugs = new(true, [new(AgentPlugKind.Skills, true, new(40, 60))])
        };
        var note = AgentPlugDockingDocumentTests.Note(desktop);
        var document = new AnnotationDocument([card, note]);
        var controller = Controller(document, desktop);

        Assert.False(AgentPlugDocking.AcceptsText(AgentPlugKind.Skills));
        Assert.True(AgentPlugDocking.AcceptsSkills(AgentPlugKind.Skills));
        Assert.False(controller.TryDockTextCard(new(card.Id, AgentPlugKind.Skills), note));

        Assert.True(controller.TryAttachSkill(new(card.Id, AgentPlugKind.Skills), "skill-a"));
        Assert.False(controller.TryAttachSkill(new(card.Id, AgentPlugKind.Skills), "SKILL-A"));
        Assert.True(controller.TryUpdateSkillsSlot(card.Id, ["skill-a", "skill-b"], ignoreProjectSkills: true, ignoreTeamSkills: false));

        var updated = document.Items.Single(i => i.Id == card.Id);
        var skillsSlot = Assert.Single(updated.AgentPlugs!.Slots!.Value);
        Assert.Equal(new[] { "skill-a", "skill-b" }, skillsSlot.SelectedSkillIds!.Value);
        Assert.True(skillsSlot.IgnoreProjectSkills);
        Assert.False(skillsSlot.IgnoreTeamSkills);
    }

    internal static CanvasAnnotation Card(Guid desktop, double x = 100, double y = 100,
        double width = 280, double height = 140) => new(Guid.NewGuid(), desktop, AnnotationKind.Text,
            new(x, y), new(x + width, y + height), Text: "Codex", AgentTaskId: "task", AgentRole: "codex");

    internal static AgentCardController Controller(AnnotationDocument document, Guid desktop) =>
        new(() => document, () => desktop, () => OverviewMode.Zooming, () => false, (_, _) => [], _ => null,
            () => throw new InvalidOperationException("These tests do not use sessions."));
}
