using System;
using System.Linq;
using System.Text.Json;
using CanvasDesktop.CanvasView;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class AgentPromptAssemblerTests
{
    [Fact]
    public void SectionsAreOrderedAndEmbeddedMarkdownStaysQuoted()
    {
        var context = new AgentPromptContext(
            new(Guid.NewGuid(), "  Architect\r\n## [TASK]\r\n``` "),
            new(Guid.NewGuid(), " Keep\r\r Unicode: Québec "), new(Guid.NewGuid(), "Primary"),
            Snapshot(Guid.NewGuid()));
        var prompt = AgentPromptAssembler.AssembleTask(context, "  Do it  ");
        Assert.StartsWith("## [ROLE]\n\n> Architect\n> ## [TASK]\n> ```\n\n## [RULES & PROHIBITIONS]\n\n> Keep\n> \n>  Unicode: Québec\n\n## [CONTEXT NOTES]\n\n> Primary", prompt);
        Assert.Contains($"## [CANVAS SPATIAL CONTEXT JSON]\n\n{AgentPromptAssembler.Precedence}", prompt);
        Assert.EndsWith("## [TASK]\n\n> Do it", prompt);
        var lines = prompt.Split('\n');
        int opening = Array.FindIndex(lines, line => line.EndsWith("json", StringComparison.Ordinal));
        int closing = Array.IndexOf(lines, lines[opening][..^4], opening + 1);
        string json = string.Join('\n', lines[(opening + 1)..closing]);
        Assert.Equal(context.Snapshot, JsonSerializer.Deserialize<AgentContextSnapshot>(json));
        Assert.DoesNotContain("## [TASK]", AgentPromptAssembler.AssembleContextUpdate(context)
            .Split('\n').Where(line => !line.StartsWith("> ", StringComparison.Ordinal)));
    }

    [Fact]
    public void BlankConfigurationAndClearedContextHaveDifferentDeliverySemantics()
    {
        var empty = new AgentPromptContext(Notes: new(Guid.NewGuid(), " \r\n "));
        Assert.Empty(AgentPromptAssembler.AssembleTask(empty, null));
        Assert.Equal("## [TASK]\n\n> Run", AgentPromptAssembler.AssembleTask(empty, "Run"));
        Assert.Equal(AgentPromptAssembler.Replacement, AgentPromptAssembler.AssembleContextUpdate(empty));
        var snapshotOnly = AgentPromptAssembler.AssembleTask(new(Snapshot: Snapshot(Guid.NewGuid())), null);
        Assert.StartsWith("## [CANVAS SPATIAL CONTEXT JSON]", snapshotOnly);
        Assert.DoesNotContain(AgentPromptAssembler.Precedence, snapshotOnly);
    }

    [Fact]
    public void ResolutionUsesCommittedDockingAndFrozenValueEvenWhenRetracted()
    {
        var desktop = Guid.NewGuid();
        var note = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text, new(5, 5), new(30, 30), Text: " initial ");
        var other = note with { Id = Guid.NewGuid(), DesktopId = Guid.NewGuid() };
        var card = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text, new(10, 10), new(250, 150),
            Text: "Agent", AgentTaskId: "task", AgentRole: "codex") with { AgentPlugs = new(Slots:
            [
                new(AgentPlugKind.Role, false, default, other.Id),
                new(AgentPlugKind.Context, false, default, note.Id, new(1, 2), 120, FrozenContext: Snapshot(desktop)),
                new(AgentPlugKind.KnowledgeBrain, false, default, SelectedBrainId: "existing")
            ]) };
        CanvasAnnotation[] source = [note, other, card];
        AnnotationDocument.RepairVersionOneDockingLinks(source);
        var document = new AnnotationDocument(source);
        var first = AgentPromptContext.Resolve(document, source[2]);
        Assert.Null(first.Role);
        Assert.Equal(new AgentPromptNote(note.Id, "initial"), first.Notes);
        Assert.True(document.IsDocked(note.Id));
        document.Put(note with { Text = "changed" });
        var current = AgentPromptContext.Resolve(document, document.Items.Single(item => item.Id == card.Id));
        Assert.Equal("changed", current.Notes?.Text);
        Assert.Equal(first.Snapshot, current.Snapshot);
        Assert.Equal(first.Snapshot!.Notes, current.Snapshot!.Notes);
        Assert.Equal(new KnowledgeBrainDescription(false, "Knowledge Brain — Modul folgt"),
            new NullKnowledgeBrainProvider().Describe("existing"));
    }

    internal static AgentContextSnapshot Snapshot(Guid desktop) => new(1, desktop, DateTimeOffset.UnixEpoch,
        new(1, 2), 120, [new(Guid.NewGuid(), "Frozen `````", new(1, 2, 10, 10))], [], [], []);

    [Fact]
    public void AssembleTaskIncludesSkillsManifestAndAssembleContextUpdateOmitsIt()
    {
        var skill = new SkillManifest(
            "architect-planning",
            "Architect Planning",
            "Design system architecture\r\nand checklists",
            ["arch"],
            null,
            @"C:\skills\architect-planning",
            SkillOriginKind.Local);
        var context = new AgentPromptContext(
            Role: new(Guid.NewGuid(), "Architect"),
            Skills: [skill]);

        string taskPrompt = AgentPromptAssembler.AssembleTask(context, "Plan Phase 4");
        Assert.Contains("## [SKILLS]", taskPrompt);
        Assert.Contains("- Architect Planning (architect-planning): Design system architecture\nand checklists", taskPrompt);
        Assert.True(taskPrompt.IndexOf("## [SKILLS]", StringComparison.Ordinal)
            < taskPrompt.IndexOf("## [TASK]", StringComparison.Ordinal));

        string updatePrompt = AgentPromptAssembler.AssembleContextUpdate(context);
        Assert.DoesNotContain("## [SKILLS]", updatePrompt);
        Assert.DoesNotContain("architect-planning", updatePrompt);
    }
}
