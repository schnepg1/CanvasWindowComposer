using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CanvasDesktop.CanvasView;
using static CanvasDesktop.Tests.AgentCableOverviewIntegrationTests;
using static CanvasDesktop.Tests.AgentPlugDockingDocumentTests;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public sealed class AgentSkillsPlugTests
{
    [Fact]
    public void SkillsPickerFiltersTogglesImportsAndClampsToWorkingArea() =>
        WorkspaceViewTests.OnSta(() =>
        {
            var temp = Directory.CreateTempSubdirectory("canvas-skills-picker-");
            try
            {
                string libRoot = Path.Combine(temp.FullName, "library");
                string extRoot = Path.Combine(temp.FullName, "external");
                WriteSkill(libRoot, "code-review", "Code Review", "Reviews PR diffs.");
                WriteSkill(extRoot, "db-migrator", "DB Migrator", "Generates SQL migrations.");

                var importer = new SkillLibraryImporter(libRoot, [("codex", extRoot)]);
                using var library = new SkillLibraryService(libRoot, importer, enableWatcher: false);
                library.RefreshAsync().GetAwaiter().GetResult();

                var picker = new AgentSkillsPickerWindow(library);
                try
                {
                    Guid cardId = Guid.NewGuid();
                    var slot = new AgentPlugSlotState(
                        AgentPlugKind.Skills,
                        true,
                        default,
                        SelectedSkillIds: ["code-review", "deleted-skill"],
                        IgnoreProjectSkills: false,
                        IgnoreTeamSkills: false);

                    (Guid Card, ImmutableArray<string> Ids, bool NoProj, bool NoTeam)? latest = null;
                    picker.SelectionChanged += (c, ids, np, nt) => latest = (c, ids, np, nt);
                    picker.Bind(cardId, slot);

                    var listPanel = Field<StackPanel>(picker, "_listPanel");
                    Assert.Equal(2, listPanel.Children.Count); // missing + code-review

                    // Import external skill
                    var importTask = picker.ImportExternalSkillsAsync();
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    importTask.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    importTask.GetAwaiter().GetResult();
                    Assert.NotNull(library.FindById("db-migrator"));
                    Assert.Equal(3, listPanel.Children.Count);

                    // Filter by search
                    var searchBox = Field<TextBox>(picker, "_searchBox");
                    searchBox.Text = "migrator";
                    Assert.Single(listPanel.Children);

                    // Toggle opt-out
                    var ignoreProj = Field<CheckBox>(picker, "_ignoreProjectBox");
                    ignoreProj.IsChecked = true;
                    Assert.NotNull(latest);
                    Assert.Equal(cardId, latest!.Value.Card);
                    Assert.True(latest.Value.NoProj);
                    Assert.False(latest.Value.NoTeam);

                    // Clamp position inside working area
                    var work = new System.Drawing.Rectangle(0, 0, 800, 600);
                    picker.PositionNear(new Point(790, 590), work);
                    Assert.True(picker.Left + picker.Width <= work.Right);
                    Assert.True(picker.Top + picker.Height <= work.Bottom);
                }
                finally
                {
                    picker.Close();
                }
            }
            finally
            {
                temp.Delete(recursive: true);
            }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void OverviewManagerOpensSkillsPickerRegistersLayerAndDropsFolderAndSkillCard() =>
        WorkspaceViewTests.OnSta(() =>
        {
            var temp = Directory.CreateTempSubdirectory("canvas-skills-overview-");
            try
            {
                string libRoot = Path.Combine(temp.FullName, "library");
                string extRoot = Path.Combine(temp.FullName, "external");
                string droppedSkillDir = Path.Combine(extRoot, "dropped-folder-skill");
                WriteSkill(libRoot, "existing-skill", "Existing Skill", "Already in library.");
                WriteSkill(extRoot, "dropped-folder-skill", "Dropped Skill", "Imported from folder drop.");

                using var host = new AgentPlugTrayTestHost();
                using var library = new SkillLibraryService(libRoot, new SkillLibraryImporter(libRoot, []), enableWatcher: false);
                library.RefreshAsync().GetAwaiter().GetResult();
                host.Overview.SkillLibrary = library;

                var view = View(host.Overview, host.Pass);
                CanvasPoint World(double x, double y) => view.LocalToWorld(view.DipToLocal(new CanvasPoint(x, y)));
                var scale = view.DpiX / view.Zoom;
                var origin = World(60, 80);
                var anchor = World(380, 140);

                var owner = AgentPlugStateTests.Card(host.Desktop, origin.X, origin.Y, 240 * scale, 140 * scale) with
                {
                    AgentPlugs = new(true, [new(AgentPlugKind.Skills, true, new(anchor.X - origin.X, anchor.Y - origin.Y))])
                };
                var skillNoteOrigin = World(60, 340);
                var skillNote = Note(host.Desktop, skillNoteOrigin.X, skillNoteOrigin.Y) with { Text = "existing-skill" };

                var doc = host.Document;
                doc.ApplyBatch(0, host.Desktop, [owner, skillNote]);
                Tick(host.Overview);

                var pose = Assert.Single(Frame(host.Pass).AgentCables);
                var tray = new AgentPlugNodeLayout(AgentCableRenderer.VisibleEnd(pose, view)).Tray;

                // 1. Clicking Skills tray opens AgentSkillsPickerWindow and registers layer + modal guard
                var trayClick = AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(tray.Left + 24, tray.Top + 14)));
                host.Click(trayClick);
                Assert.NotNull(host.Overview.SkillsPicker);
                Assert.True(host.Overview.SkillsPicker!.IsVisible);
                var coordinator = Field<CanvasLayerCoordinator>(host.Overview, "_layerCoordinator");
                Assert.True(coordinator.IsRegistered("AgentSkillsPicker"));
                host.Overview.CloseSkillsPicker();
                Assert.False(host.Overview.SkillsPicker.IsVisible);
                host.Pass.Activate();
                Tick(host.Overview);

                // 2. Dragging a skill placeholder card onto the Skills tray attaches the skill without prompting
                int prompts = 0;
                host.Overview.PromptConfirmationDialog = (_, _, prompt) => { prompts++; return (false, prompt); };
                var downNote = AgentPlugTrayTestHost.At(view.WorldToLocal(new CanvasPoint(skillNote.A.X + 12, skillNote.A.Y + 12)));
                var dropOnTray = AgentPlugTrayTestHost.At(view.DipToLocal(new CanvasPoint(tray.Left + 30, tray.Top + 14)));
                host.Down(downNote);
                Assert.True(host.Pass.Capture);
                host.Move(dropOnTray);
                Tick(host.Overview);
                Assert.Equal(new AgentCableKey(owner.Id, AgentPlugKind.Skills), Frame(host.Pass).AgentTrayHighlight);
                host.Up(dropOnTray);
                Assert.Equal(0, prompts);
                var afterNoteDrop = doc.Items.Single(i => i.Id == owner.Id).AgentPlugs!.Slots!.Value.Single(s => s.Kind == AgentPlugKind.Skills);
                Assert.Contains("existing-skill", afterNoteDrop.SelectedSkillIds!.Value);

                // 3. Dropping a folder path containing SKILL.md imports it and attaches its ID
                host.Overview.Selection.Clear();
                var folderNoteOrigin = World(220, 340);
                var folderNote = Note(host.Desktop, folderNoteOrigin.X, folderNoteOrigin.Y) with { Text = droppedSkillDir };
                doc.Put(folderNote);
                Tick(host.Overview);
                Assert.Single(Frame(host.Pass).AgentCables);
                var downFolder = AgentPlugTrayTestHost.At(view.WorldToLocal(new CanvasPoint(folderNote.A.X + 12, folderNote.A.Y + 12)));
                host.Down(downFolder);
                host.Move(dropOnTray);
                Tick(host.Overview);
                Assert.Equal(new AgentCableKey(owner.Id, AgentPlugKind.Skills), Frame(host.Pass).AgentTrayHighlight);
                host.Up(dropOnTray);

                var afterFolderDrop = doc.Items.Single(i => i.Id == owner.Id).AgentPlugs!.Slots!.Value.Single(s => s.Kind == AgentPlugKind.Skills);
                Assert.Contains("dropped-folder-skill", afterFolderDrop.SelectedSkillIds!.Value);
                Assert.True(Directory.Exists(Path.Combine(libRoot, "dropped-folder-skill")));
            }
            finally
            {
                temp.Delete(recursive: true);
            }
        });

    private static void WriteSkill(string root, string slug, string name, string description)
    {
        string dir = Path.Combine(root, slug);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\ndescription: {description}\n---\n\n# {name}\n");
    }
}
