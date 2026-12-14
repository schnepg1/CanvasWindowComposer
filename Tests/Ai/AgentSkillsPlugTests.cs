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
                    Assert.Equal(4, listPanel.Children.Count); // active and missing sections

                    // Import external skill
                    var importTask = picker.ImportExternalSkillsAsync();
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    importTask.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                    importTask.GetAwaiter().GetResult();
                    Assert.NotNull(library.FindById("db-migrator"));
                    Assert.Equal(6, listPanel.Children.Count);

                    // Filter by search
                    var searchBox = Field<TextBox>(picker, "_searchBox");
                    searchBox.Text = "migrator";
                    Assert.Equal(2, listPanel.Children.Count); // available heading and match

                    // Toggle opt-out
                    var ignoreProj = Field<CheckBox>(picker, "_ignoreProjectBox");
                    ignoreProj.IsChecked = true;
                    Assert.NotNull(latest);
                    Assert.Equal(cardId, latest!.Value.Card);
                    Assert.True(latest.Value.NoProj);
                    Assert.False(latest.Value.NoTeam);

                    // Clamp position inside working area (including 150% DPI before Show)
                    var work = new System.Drawing.Rectangle(0, 0, 1200, 900);
                    picker.PositionNear(new Point(1180, 880), work, dpiScaleX: 1.5, dpiScaleY: 1.5);
                    Assert.True(picker.Left + picker.Width <= work.Right / 1.5);
                    Assert.True(picker.Top + picker.Height <= work.Bottom / 1.5);
                }
                finally
                {
                    picker.Dispose();
                }
            }
            finally
            {
                temp.Delete(recursive: true);
            }
        });

    [Fact]
    public void PickerGroupsEffectiveSkillsFirstAndUpdatesOnSelectionAndInheritanceChanges() =>
        WorkspaceViewTests.OnSta(() =>
        {
            var temp = Directory.CreateTempSubdirectory("canvas-skills-sorting-");
            try
            {
                string root = Path.Combine(temp.FullName, "library");
                WriteSkill(root, "z-team", "Zulu Team", "Team skill");
                WriteSkill(root, "a-agent", "Alpha Agent", "Agent skill");
                WriteSkill(root, "b-free", "Beta Available", "Available skill");
                using var library = new SkillLibraryService(root, new SkillLibraryImporter(root, []), enableWatcher: false);
                library.RefreshAsync().GetAwaiter().GetResult();
                using var picker = new AgentSkillsPickerWindow(library);
                var ids = new List<string> { "a-agent", "missing" };
                bool ignoreTeam = false;
                picker.SelectionChanged += (_, selected, _, ignore) => { ids = selected.ToList(); ignoreTeam = ignore; };
                picker.ResolveSkills = _ => new ResolvedCardSkills(
                    ids.Where(id => library.FindById(id) != null)
                        .Select(id => new ResolvedSkillEntry(library.FindById(id)!, SkillProvenance.Agent))
                        .Concat(ignoreTeam ? [] : [new ResolvedSkillEntry(library.FindById("z-team")!, SkillProvenance.Team)]).ToList(),
                    [], [], false, ignoreTeam);
                var slot = new AgentPlugSlotState(AgentPlugKind.Skills, true, default, SelectedSkillIds: [.. ids]);
                picker.Bind(Guid.NewGuid(), slot);
                var list = Field<StackPanel>(picker, "_listPanel");
                string[] Texts() => list.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
                string RowName(int index) => ((TextBlock)((DockPanel)((StackPanel)((Border)list.Children[index]).Child).Children[0]).Children[2]).Text;
                Assert.Equal(new[] { "Active skills", "Missing skills", "Available skills" }, Texts());
                Assert.Equal("Alpha Agent", RowName(1));
                Assert.Equal("Zulu Team", RowName(2));
                var teamPanel = (StackPanel)((Border)list.Children[2]).Child;
                Assert.Equal("Active via Team", ((TextBlock)teamPanel.Children[1]).Text);
                Assert.False(((CheckBox)((DockPanel)teamPanel.Children[0]).Children[0]).IsChecked);
                var availablePanel = (StackPanel)((Border)list.Children[list.Children.Count - 1]).Child;
                ((CheckBox)((DockPanel)availablePanel.Children[0]).Children[0]).IsChecked = true;
                Assert.Contains("b-free", ids);
                Assert.Equal("Beta Available", RowName(2));
                Field<CheckBox>(picker, "_ignoreTeamBox").IsChecked = true;
                Assert.Equal("Zulu Team", RowName(list.Children.Count - 1));
                Field<TextBox>(picker, "_searchBox").Text = "zulu";
                Assert.Equal(new[] { "Available skills" }, Texts());
                Field<TextBox>(picker, "_searchBox").Text = "";
                picker.Bind(Guid.NewGuid(), slot);
                Assert.Equal(new[] { "Active skills", "Missing skills", "Available skills" }, Texts());
            }
            finally { temp.Delete(recursive: true); }
        });

    [Fact]
    [Trait("Category","Desktop")]
    public void CloseWithoutDisposeHidesPickerAndAllowsReopening() =>
        WorkspaceViewTests.OnSta(() =>
        {
            var temp = Directory.CreateTempSubdirectory("canvas-skills-close-");
            try
            {
                string libRoot = Path.Combine(temp.FullName, "library");
                using var library = new SkillLibraryService(libRoot, new SkillLibraryImporter(libRoot, []), enableWatcher: false);
                var picker = new AgentSkillsPickerWindow(library);
                int closeRequests = 0;
                picker.CloseRequested += () => closeRequests++;
                try
                {
                    picker.Show();
                    Assert.True(picker.IsVisible);

                    picker.Close(); // Simulates Alt+F4 when not disposing
                    Assert.False(picker.IsVisible);
                    Assert.Equal(1, closeRequests);

                    picker.Show(); // Must remain reusable without InvalidOperationException
                    Assert.True(picker.IsVisible);
                }
                finally
                {
                    picker.Dispose();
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
                var tray = AgentPlugNodeLayout.For(pose, view).Tray;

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

                var deadline = Environment.TickCount64 + 3000;
                while (Environment.TickCount64 < deadline)
                {
                    System.Windows.Forms.Application.DoEvents();
                    var slot = doc.Items.Single(i => i.Id == owner.Id).AgentPlugs!.Slots!.Value.Single(s => s.Kind == AgentPlugKind.Skills);
                    if (slot.SelectedSkillIds is { IsDefaultOrEmpty: false } ids && ids.Contains("dropped-folder-skill"))
                        break;
                    System.Threading.Thread.Sleep(15);
                }

                var afterFolderDrop = doc.Items.Single(i => i.Id == owner.Id).AgentPlugs!.Slots!.Value.Single(s => s.Kind == AgentPlugKind.Skills);
                Assert.Contains("dropped-folder-skill", afterFolderDrop.SelectedSkillIds!.Value);
                Assert.True(Directory.Exists(Path.Combine(libRoot, "dropped-folder-skill")));
            }
            finally
            {
                temp.Delete(recursive: true);
            }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void DroppingWorkspaceItemFolderIntoSkillsTrayImportsAndAttachesSkill() =>
        WorkspaceViewTests.OnSta(() =>
        {
            var temp = Directory.CreateTempSubdirectory("canvas-skills-ws-drop-");
            try
            {
                string libRoot = Path.Combine(temp.FullName, "library");
                string extRoot = Path.Combine(temp.FullName, "external");
                string droppedSkillDir = Path.Combine(extRoot, "ws-folder-skill");
                WriteSkill(extRoot, "ws-folder-skill", "WS Folder Skill", "Imported from WorkspaceItem folder.");

                using var host = new AgentPlugTrayTestHost();
                using var library = new SkillLibraryService(libRoot, new SkillLibraryImporter(libRoot, []), enableWatcher: false);
                host.Overview.SkillLibrary = library;

                using var wsHarness = new WorkspaceHarness();
                var view = View(host.Overview, host.Pass);
                CanvasPoint World(double x, double y) => view.LocalToWorld(view.DipToLocal(new CanvasPoint(x, y)));
                var scale = view.DpiX / view.Zoom;
                var origin = World(60, 80);
                var anchor = World(380, 140);

                var owner = AgentPlugStateTests.Card(host.Desktop, origin.X, origin.Y, 240 * scale, 140 * scale) with
                {
                    AgentPlugs = new(true, [new(AgentPlugKind.Skills, true, new(anchor.X - origin.X, anchor.Y - origin.Y))])
                };
                host.Document.ApplyBatch(0, host.Desktop, [owner]);

                var folderStart = World(60, 340);
                var folderItem = new WorkspaceItem
                {
                    DesktopId = host.Desktop,
                    IsFolder = true,
                    Target = droppedSkillDir,
                    Name = "WS Folder Skill",
                    Bounds = new WorldRect { X = folderStart.X, Y = folderStart.Y, W = 120 * scale, H = 80 * scale }
                };
                wsHarness.Workspace.Document.Items.Add(folderItem);
                host.Overview.AttachPlaceholderWorkspace(wsHarness.Workspace);
                Tick(host.Overview);

                var pose = Assert.Single(Frame(host.Pass).AgentCables);
                var tray = AgentPlugNodeLayout.For(pose, view).Tray;
                var dropLocal = view.DipToLocal(new CanvasPoint(tray.Left + 30, tray.Top + 14));
                var dropWorld = view.LocalToWorld(dropLocal);
                var pointer = new CanvasPointer(0, dropLocal, CanvasPointerButton.Left, CanvasModifiers.None, view);
                var before = new CanvasSelectionItem(
                    new(CanvasItemKind.Window, folderItem.Id),
                    new(folderItem.Bounds.X, folderItem.Bounds.Y, folderItem.Bounds.W, folderItem.Bounds.H),
                    folderItem.Name);
                var move = new CanvasSelectionMove(
                    [before],
                    dropWorld.X - folderStart.X,
                    dropWorld.Y - folderStart.Y,
                    dropWorld,
                    pointer);

                host.Overview.MoveSelection(move);

                var deadline = Environment.TickCount64 + 3000;
                while (Environment.TickCount64 < deadline)
                {
                    System.Windows.Forms.Application.DoEvents();
                    var slot = host.Document.Items.Single(i => i.Id == owner.Id).AgentPlugs!.Slots!.Value.Single(s => s.Kind == AgentPlugKind.Skills);
                    if (slot.SelectedSkillIds is { IsDefaultOrEmpty: false } ids && ids.Contains("ws-folder-skill"))
                        break;
                    System.Threading.Thread.Sleep(15);
                }

                var updatedSlot = host.Document.Items.Single(i => i.Id == owner.Id).AgentPlugs!.Slots!.Value.Single(s => s.Kind == AgentPlugKind.Skills);
                Assert.Contains("ws-folder-skill", updatedSlot.SelectedSkillIds!.Value);
                Assert.True(Directory.Exists(Path.Combine(libRoot, "ws-folder-skill")));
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
