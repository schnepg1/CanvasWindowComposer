using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentTemplateStoreTests
{
    [Fact]
    public void SaveFindDelete_PersistsAtomicallyAndReloadsFromDisk()
    {
        var dir = Directory.CreateTempSubdirectory("canvas-agent-templates-");
        try
        {
            string filePath = Path.Combine(dir.FullName, "agent-templates.json");
            var store = new AgentTemplateStore(filePath);
            Assert.Empty(store.Templates);

            int changedCount = 0;
            store.Changed += () => changedCount++;

            var saved = store.Save(new AgentTemplate(
                Guid.Empty,
                "  Architect Reviewer  ",
                "claude",
                "You review architecture plans.",
                "Never modify production files.",
                ["architect-planning", "code-reviewer", "ARCHITECT-PLANNING"],
                IgnoreProjectSkills: true,
                IgnoreTeamSkills: false,
                default,
                default));

            Assert.NotEqual(Guid.Empty, saved.Id);
            Assert.Equal("Architect Reviewer", saved.Name);
            Assert.Equal("claude", saved.ProfileId);
            Assert.Equal("You review architecture plans.", saved.RoleText);
            Assert.Equal("Never modify production files.", saved.RulesText);
            Assert.Equal(["architect-planning", "code-reviewer"], saved.SkillIds);
            Assert.True(saved.IgnoreProjectSkills);
            Assert.False(saved.IgnoreTeamSkills);
            Assert.Equal(1, changedCount);
            Assert.True(File.Exists(filePath));

            // Reload from disk in a fresh store instance.
            var reloaded = new AgentTemplateStore(filePath);
            var foundByName = reloaded.Find("architect reviewer");
            var foundById = reloaded.Find(saved.Id.ToString());
            Assert.NotNull(foundByName);
            Assert.Equal(saved, foundByName);
            Assert.Equal(saved, foundById);
            Assert.Null(reloaded.Find("does-not-exist"));

            // Update existing template preserves CreatedAtUtc.
            var updated = reloaded.Save(saved with { Name = "Senior Architect", IgnoreTeamSkills = true });
            Assert.Equal(saved.Id, updated.Id);
            Assert.Equal(saved.CreatedAtUtc, updated.CreatedAtUtc);
            Assert.True(updated.UpdatedAtUtc >= saved.UpdatedAtUtc);
            Assert.True(updated.IgnoreTeamSkills);

            // Delete removes from store and disk.
            Assert.True(reloaded.Delete(saved.Id));
            Assert.False(reloaded.Delete(saved.Id));
            Assert.Empty(reloaded.Templates);
            Assert.Empty(new AgentTemplateStore(filePath).Templates);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Save_ThrowsOnEmptyName()
    {
        var dir = Directory.CreateTempSubdirectory("canvas-agent-templates-invalid-");
        try
        {
            var store = new AgentTemplateStore(Path.Combine(dir.FullName, "agent-templates.json"));
            Assert.Throws<ArgumentException>(() => store.Save(new AgentTemplate(
                Guid.Empty, "   ", "codex", null, null, [], false, false, default, default)));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void LocalCardConfiguration_DoesNotPolluteGlobalTemplateStore_UntilExplicitlyExtractedAndSaved()
    {
        var dir = Directory.CreateTempSubdirectory("canvas-agent-templates-isolation-");
        try
        {
            string filePath = Path.Combine(dir.FullName, "agent-templates.json");
            var store = new AgentTemplateStore(filePath);
            var desktop = Guid.NewGuid();
            var roleNote = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text, new(0, 0), new(180, 90), Text: "Local role");
            var rulesNote = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text, new(0, 0), new(180, 90), Text: "Local rules");
            var cardId = Guid.NewGuid();
            var card = new CanvasAnnotation(cardId, desktop, AnnotationKind.Text, new(100, 100), new(380, 240), Text: "Local Card", AgentTaskId: cardId.ToString("N"), AgentRole: "gemini")
            {
                AgentPlugs = new AgentCardPlugsState(Expanded: true, Slots:
                [
                    new AgentPlugSlotState(AgentPlugKind.Role, true, new(140, -56), DockedTextCardId: roleNote.Id),
                    new AgentPlugSlotState(AgentPlugKind.Rules, true, new(-56, 70), DockedTextCardId: rulesNote.Id),
                    new AgentPlugSlotState(AgentPlugKind.Skills, true, new(280, 196),
                        SelectedSkillIds: ["skill-a", "skill-b"],
                        IgnoreProjectSkills: true,
                        IgnoreTeamSkills: true)
                ])
            };

            var document = new AnnotationDocument([card, roleNote, rulesNote]);

            // Configuring a local card on the canvas must never auto-write to agent-templates.json.
            Assert.Empty(store.Templates);
            Assert.False(File.Exists(filePath));

            // Explicit promotion extracts all card configuration into a template.
            var extracted = AgentTemplateStore.ExtractFromCard("Promoted Gemini", card, document);
            var saved = store.Save(extracted);

            Assert.Single(store.Templates);
            Assert.Equal("Promoted Gemini", saved.Name);
            Assert.Equal("gemini", saved.ProfileId);
            Assert.Equal("Local role", saved.RoleText);
            Assert.Equal("Local rules", saved.RulesText);
            Assert.Equal(["skill-a", "skill-b"], saved.SkillIds);
            Assert.True(saved.IgnoreProjectSkills);
            Assert.True(saved.IgnoreTeamSkills);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Save_ConcurrentWritesRemainThreadSafeAndValidJson()
    {
        var dir = Directory.CreateTempSubdirectory("canvas-agent-templates-concurrent-");
        try
        {
            string filePath = Path.Combine(dir.FullName, "agent-templates.json");
            var store = new AgentTemplateStore(filePath);

            var tasks = Enumerable.Range(0, 12).Select(i => Task.Run(() =>
                store.Save(new AgentTemplate(
                    Guid.Empty,
                    $"Template-{i}",
                    "codex",
                    $"Role {i}",
                    null,
                    [$"skill-{i}"],
                    false,
                    false,
                    default,
                    default))));

            await Task.WhenAll(tasks);

            Assert.Equal(12, store.Templates.Count);
            var reloaded = new AgentTemplateStore(filePath);
            Assert.Equal(12, reloaded.Templates.Count);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
