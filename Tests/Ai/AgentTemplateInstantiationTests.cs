using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentTemplateInstantiationTests
{
    [Fact]
    public async Task BuildCardBatch_RestoresProfileDockedNotesAndSkillsPlugState()
    {
        var dir = Directory.CreateTempSubdirectory("canvas-template-instantiate-");
        try
        {
            string libraryRoot = Path.Combine(dir.FullName, "skills");
            using var library = new SkillLibraryService(libraryRoot, enableWatcher: false);
            await library.AddOrUpdateLocalSkillAsync("skill-alpha", "Alpha", "Alpha skill", "Body");
            await library.AddOrUpdateLocalSkillAsync("proj-skill", "Project Skill", "Project skill", "Body");

            var desktop = Guid.NewGuid();
            var projectZone = new WorkspaceZone
            {
                DesktopId = desktop,
                Name = "Project",
                Bounds = new() { X = 0, Y = 0, W = 1200, H = 900 },
                ProjectFolderPath = dir.FullName,
                SkillIds = ["proj-skill"]
            };

            var template = new AgentTemplate(
                Guid.NewGuid(),
                "Builder Agent",
                "claude",
                "Implement Phase 5 cleanly.",
                "Do not touch unrelated modules.",
                ["skill-alpha"],
                IgnoreProjectSkills: true,
                IgnoreTeamSkills: false,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);

            var batch = AgentTemplateCardFactory.BuildCardBatch(
                template,
                desktop,
                new CanvasPoint(150, 200),
                taskId: null,
                workingFolder: dir.FullName);

            Assert.Equal(3, batch.Count);
            var document = new AnnotationDocument(batch);
            var card = batch[0];

            Assert.Equal("Builder Agent", card.Text);
            Assert.Equal("claude", card.AgentRole);
            Assert.Equal(dir.FullName, card.AgentWorkingFolder);
            Assert.True(card.AgentPlugs?.Expanded);

            var promptContext = AgentPromptContext.Resolve(document, card);
            Assert.Equal("Implement Phase 5 cleanly.", promptContext.Role?.Text);
            Assert.Equal("Do not touch unrelated modules.", promptContext.Rules?.Text);

            var resolvedSkills = SkillInheritanceResolver.Resolve(card, [projectZone], library);
            Assert.Single(resolvedSkills.ActiveSkills);
            Assert.Equal("skill-alpha", resolvedSkills.ActiveSkills[0].Manifest.Id);
            Assert.Equal(["proj-skill"], resolvedSkills.SuppressedProjectSkillIds);
            Assert.True(resolvedSkills.IgnoreProjectSkills);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void TeamPodService_AddAgentFromTemplate_CreatesCardWithDockedNotesInMissionAndSupportsUndo()
    {
        using var rig = new WorkspaceHarness();
        var desktop = rig.Desktops.CurrentDesktopId;
        var annotations = new AnnotationDocument();
        var teamPods = new TeamPodService(rig.Workspace, annotations);

        var missionId = teamPods.CreateMission(desktop, "Phase 5 Team", new CanvasPoint(400, 400));
        Assert.NotNull(missionId);
        var mission = rig.Workspace.Document.Zones.Single(z => z.Id == missionId!.Value);

        var template = new AgentTemplate(
            Guid.NewGuid(),
            "QA Specialist",
            "gemini",
            "Verify all edge cases.",
            "Always run Release tests.",
            ["test-runner"],
            IgnoreProjectSkills: false,
            IgnoreTeamSkills: true,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);

        Assert.True(teamPods.AddAgentFromTemplate(missionId!.Value, template));

        var cards = annotations.Items.Where(a => a.AgentTaskId == mission.AgentTaskId && a.IsAgentCard()).ToArray();
        var card = Assert.Single(cards);
        Assert.Equal("QA Specialist", card.Text);
        Assert.Equal("gemini", card.AgentRole);

        var promptContext = AgentPromptContext.Resolve(annotations, card);
        Assert.Equal("Verify all edge cases.", promptContext.Role?.Text);
        Assert.Equal("Always run Release tests.", promptContext.Rules?.Text);

        var skillsSlot = card.AgentPlugs?.Slots?.Single(s => s.Kind == AgentPlugKind.Skills);
        Assert.NotNull(skillsSlot);
        Assert.Equal(["test-runner"], skillsSlot!.SelectedSkillIds!.Value.ToArray());
        Assert.True(skillsSlot.IgnoreTeamSkills);

        // Undo removes card and its docked notes cleanly.
        Assert.True(annotations.Undo(desktop));
        Assert.Empty(annotations.Items);
    }

    [Fact]
    public void AgentCardContextMenuBuilder_ExposesSaveAsTemplateAndApplyTemplate()
    {
        var card = new CanvasAnnotation(
            Guid.NewGuid(),
            Guid.NewGuid(),
            AnnotationKind.Text,
            new(0, 0),
            new(280, 140),
            Text: "Worker",
            AgentRole: "codex");

        var template = new AgentTemplate(
            Guid.NewGuid(),
            "Saved Worker",
            "claude",
            "Role",
            null,
            ["skill-1"],
            false,
            false,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);

        bool saveClicked = false;
        AgentTemplate? createdFrom = null;

        using var menu = AgentCardContextMenuBuilder.Build(
            card,
            isLive: false,
            _ => { },
            () => { },
            () => { },
            () => { },
            () => { },
            () => { },
            () => { },
            onSaveAsTemplate: () => saveClicked = true,
            templates: [template],
            onCreateFromTemplate: t => createdFrom = t);

        var saveItem = menu.Items.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.Text == "Save as Agent Template…");
        Assert.NotNull(saveItem);
        saveItem!.PerformClick();
        Assert.True(saveClicked);

        var newFromItem = menu.Items.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.Text == "Apply Template");
        Assert.NotNull(newFromItem);
        var templateSubItem = Assert.Single(newFromItem!.DropDownItems.OfType<ToolStripMenuItem>());
        Assert.Equal("Saved Worker", templateSubItem.Text);
        templateSubItem.PerformClick();
        Assert.Equal(template, createdFrom);
    }

    [Fact]
    public void ApplyTemplateToCard_UpdatesExistingCardInsteadOfCreatingAnother()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            using var host = new AgentPlugTrayTestHost();
            var card = new CanvasAnnotation(Guid.NewGuid(), host.Desktop, AnnotationKind.Text,
                new(100, 100), new(380, 240), Text: "Original Agent", AgentTaskId: "task-1", AgentRole: "codex");
            host.Document.Put(card);
            var template = new AgentTemplate(
                Guid.NewGuid(),
                "Qwen4 · Jcode Full",
                "strata-full",
                "Act as the template role.",
                "Follow the template rules.",
                ["skill-alpha"],
                IgnoreProjectSkills: false,
                IgnoreTeamSkills: true,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);

            Assert.True(host.Overview.ApplyTemplateToCard(card.Id, template));

            var updated = Assert.Single(host.Document.Items, item => item.IsAgentCard());
            Assert.Equal(card.Id, updated.Id);
            Assert.Equal("Qwen4 · Jcode Full", updated.Text);
            Assert.Equal("strata-full", updated.AgentRole);
            Assert.Equal(card.Bounds, updated.Bounds);
            var context = AgentPromptContext.Resolve(host.Document, updated);
            Assert.Equal("Act as the template role.", context.Role?.Text);
            Assert.Equal("Follow the template rules.", context.Rules?.Text);
            var skillsSlot = Assert.Single(updated.AgentPlugs!.Slots!.Value, slot => slot.Kind == AgentPlugKind.Skills);
            Assert.Equal(["skill-alpha"], skillsSlot.SelectedSkillIds!.Value.ToArray());
            Assert.True(skillsSlot.IgnoreTeamSkills);
        });
    }

    [Fact]
    public void MissionControlWindow_ShowMission_IncludesAddFromTemplateAction()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var zone = new ZoneView(
                Guid.NewGuid(),
                "AI Mission Control: Alpha",
                "#A78BFA",
                new WorldRect { X = 0, Y = 0, W = 500, H = 400 }) { AgentTaskId = "task-alpha" };

            var template = new AgentTemplate(
                Guid.NewGuid(),
                "Template Reviewer",
                "claude",
                "Review diffs.",
                null,
                ["code-reviewer"],
                false,
                false,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);

            AgentTemplate? addedTemplate = null;
            var window = new MissionControlWindow(IntPtr.Zero, new MockAgentSessionManager());
            try
            {
                window.ShowMission(
                    zone,
                    [],
                    _ => { },
                    _ => true,
                    _ => true,
                    templates: [template],
                    addAgentFromTemplate: t =>
                    {
                        addedTemplate = t;
                        return true;
                    });

                var combo = WorkspaceViewTests.Descendants(window).OfType<System.Windows.Controls.ComboBox>().FirstOrDefault();
                Assert.NotNull(combo);
                Assert.Equal(template, combo!.SelectedItem);

                var addBtn = WorkspaceViewTests.Descendants(window).OfType<Wpf.Ui.Controls.Button>()
                    .FirstOrDefault(b => Equals(b.Content, "Add template"));
                Assert.NotNull(addBtn);
                addBtn!.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(template, addedTemplate);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static T? FindVisualChild<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject =>
        FindVisualChildren<T>(root).FirstOrDefault();

    private static System.Collections.Generic.IEnumerable<T> FindVisualChildren<T>(System.Windows.DependencyObject root)
        where T : System.Windows.DependencyObject
    {
        if (root is System.Windows.Controls.ContentControl cc && cc.Content is System.Windows.DependencyObject contentDep)
        {
            if (contentDep is T match) yield return match;
            foreach (var child in FindVisualChildren<T>(contentDep)) yield return child;
        }
        else if (root is System.Windows.Controls.Panel panel)
        {
            foreach (System.Windows.UIElement child in panel.Children)
            {
                if (child is T match) yield return match;
                foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
            }
        }
        else if (root is System.Windows.Controls.Border { Child: { } borderChild })
        {
            if (borderChild is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(borderChild)) yield return nested;
        }
    }
}
