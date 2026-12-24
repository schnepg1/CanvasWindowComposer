using System.Text.Json;

namespace CanvasDesktop.Tests;

public sealed class KanbanPersistenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "canvas-kanban-tests-" + Guid.NewGuid().ToString("N"));
    private string PathToWorkspace => Path.Combine(_directory, "workspace.json");

    [Fact]
    public void FirstReorderMaterializesLegacyOrderInOtherColumnsAndSurvivesReload()
    {
        var document = Document(out var board);
        var early = KanbanTestData.Task("Earlier");
        var doneEarly = KanbanTestData.Task("Done first", KanbanTaskStatus.Done);
        var doneLate = KanbanTestData.Task("Done last", KanbanTaskStatus.Done);
        early.CreatedAtUtc = doneEarly.CreatedAtUtc = KanbanTestData.Utc.AddHours(-1);
        early.DependencyIds.Add(doneEarly.Id);
        var original = board.Tasks[0];
        board.Tasks.AddRange([doneLate, early, doneEarly]);
        var service = new KanbanBoardService(board);
        Assert.True(service.MoveTask(early.Id, early.Status, 1, KanbanTestData.Utc.AddHours(1), out var changed).Success);
        Assert.True(changed);
        var store = new WorkspaceStore(PathToWorkspace);
        store.Save(document);
        var saved = Assert.Single(store.Load(out var warning).KanbanBoards);
        Assert.Null(warning);
        Assert.Equal(KanbanRules.OrderedBoardSchemaVersion, saved.SchemaVersion);
        var view = KanbanRules.ToView(saved)!;
        Assert.Equal(new[] { original.Id, early.Id, doneEarly.Id, doneLate.Id }, view.Tasks.Select(item => item.Id));
        Assert.Equal(early.UpdatedAtUtc, view.Tasks[1].UpdatedAtUtc);
        Assert.Equal(doneEarly.Id, Assert.Single(view.Tasks[1].DependencyIds));
        Assert.True(KanbanInlineLayout.TryLayout(1000, 500, null, view, out var layout));
        Assert.Equal(original.Id, layout.Columns[0].Cards[0].TaskId);
    }

    [Fact]
    public void LegacyV1LoadsMigratesInMemoryAndSavesV2()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathToWorkspace, "{\"Version\":1,\"Items\":[],\"Cameras\":{},\"Zones\":[]}");
        var store = new WorkspaceStore(PathToWorkspace);
        var loaded = store.Load(out var warning);
        Assert.Null(warning);
        Assert.Equal(WorkspaceStore.CurrentVersion, loaded.Version);
        Assert.Empty(loaded.KanbanBoards);

        store.Save(loaded);
        using var json = JsonDocument.Parse(File.ReadAllText(PathToWorkspace));
        Assert.Equal(2, json.RootElement.GetProperty("Version").GetInt32());
        Assert.Equal(JsonValueKind.Array, json.RootElement.GetProperty("KanbanBoards").ValueKind);
        Assert.Equal(WorkspaceStore.CurrentVersion, store.Load(out _).Version);
    }

    [Fact]
    public void BoardRoundTripPreservesEveryTaskFieldAndUsesStableNamesWithoutHandles()
    {
        var document = Document(out var board);
        var done = KanbanTestData.Task("Done prerequisite", KanbanTaskStatus.Done);
        var task = board.Tasks[0];
        task.DependencyIds.Add(done.Id);
        board.Tasks.Add(done);
        task.Description = "Line one\nLine two";
        task.Status = KanbanTaskStatus.Review;
        task.CreatedAtUtc = task.CreatedAtUtc.AddHours(-1);
        var store = new WorkspaceStore(PathToWorkspace);
        store.Save(document);

        var loaded = store.Load(out _);
        var loadedBoard = Assert.Single(loaded.KanbanBoards);
        Assert.Equal(board.Id, loadedBoard.Id);
        Assert.Equal(board.ProjectId, loadedBoard.ProjectId);
        var loadedTask = loadedBoard.Tasks.Single(candidate => candidate.Id == task.Id);
        Assert.Equal(task.Title, loadedTask.Title);
        Assert.Equal(task.Description, loadedTask.Description);
        Assert.Equal(KanbanTaskStatus.Review, loadedTask.Status);
        Assert.Equal(task.DependencyIds, loadedTask.DependencyIds);
        Assert.Equal(task.CreatedAtUtc, loadedTask.CreatedAtUtc);
        Assert.Equal(task.UpdatedAtUtc, loadedTask.UpdatedAtUtc);
        string json = File.ReadAllText(PathToWorkspace);
        Assert.Contains("\"Status\": \"Review\"", json);
        Assert.DoesNotContain("HWND", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Handle", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SavedStateDeepClonesBoardsTasksAndDependencyLists()
    {
        var document = Document(out var board);
        var prerequisite = KanbanTestData.Task("Prerequisite", KanbanTaskStatus.Done);
        board.Tasks[0].DependencyIds.Add(prerequisite.Id);
        board.Tasks.Add(prerequisite);
        var saved = WorkspacePersistence.SavedState(document);
        var savedTask = saved.KanbanBoards[0].Tasks.Single(task => task.Id == board.Tasks[0].Id);
        board.Tasks[0].Title = "Changed after snapshot";
        board.Tasks[0].DependencyIds.Clear();
        board.Tasks.Clear();
        Assert.Equal("Original task", savedTask.Title);
        Assert.Equal(prerequisite.Id, Assert.Single(savedTask.DependencyIds));
        Assert.Equal(2, saved.KanbanBoards[0].Tasks.Count);
        Assert.NotSame(document.KanbanBoards, saved.KanbanBoards);
    }

    [Fact]
    public void CorruptPrimaryRecoversBoardContainingBackupAndPreservesCorruptBytes()
    {
        var document = Document(out var board);
        var store = new WorkspaceStore(PathToWorkspace);
        store.Save(document);
        board.Tasks[0].Title = "New title";
        store.Save(document);
        File.WriteAllText(PathToWorkspace, "{broken");

        var recovered = store.Load(out var warning);
        Assert.Contains("backup", warning);
        Assert.Equal("Original task", Assert.Single(Assert.Single(recovered.KanbanBoards).Tasks).Title);
        Assert.Equal("{broken", File.ReadAllText(Directory.GetFiles(_directory, "*.corrupt-*").Single()));
    }

    [Fact]
    public void UnsupportedPrimaryVersionFallsBackToBoardContainingBackup()
    {
        var document = Document(out _);
        var store = new WorkspaceStore(PathToWorkspace);
        store.Save(document);
        File.Copy(PathToWorkspace, PathToWorkspace + ".bak", overwrite: true);
        File.WriteAllText(PathToWorkspace, "{\"Version\":3,\"Items\":[],\"Cameras\":{},\"Zones\":[]}");

        var recovered = store.Load(out var warning);
        Assert.Contains("backup", warning);
        Assert.Single(recovered.KanbanBoards);
        Assert.Equal(WorkspaceStore.CurrentVersion, recovered.Version);
        Assert.Contains("corrupt-", Directory.GetFiles(_directory).Single(path => path.Contains("corrupt-")));
    }

    [Fact]
    public void InvalidPrimaryAndBackupRemainByteIdenticalAndDisableWrites()
    {
        Directory.CreateDirectory(_directory);
        const string primary = "{\"Version\":2,\"Items\":[],\"Cameras\":{},\"Zones\":[],\"KanbanBoards\":[{\"SchemaVersion\":1}]}";
        const string backup = "{bad backup";
        File.WriteAllText(PathToWorkspace, primary);
        File.WriteAllText(PathToWorkspace + ".bak", backup);
        var persistence = new WorkspacePersistence(new WorkspaceStore(PathToWorkspace));
        Assert.False(persistence.CanSave);
        Assert.False(persistence.Save());
        Assert.Equal(primary, File.ReadAllText(PathToWorkspace));
        Assert.Equal(backup, File.ReadAllText(PathToWorkspace + ".bak"));
    }

    [Fact]
    public void SaveRejectsV1AndLoadRejectsUnsupportedVersions()
    {
        var document = Document(out _);
        document.Version = 1;
        Assert.Throws<InvalidDataException>(() => new WorkspaceStore(PathToWorkspace).Save(document));
        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathToWorkspace, "{\"Version\":3,\"Items\":[],\"Cameras\":{},\"Zones\":[]}");
        Assert.Throws<IOException>(() => new WorkspaceStore(PathToWorkspace).Load(out _));
    }

    [Fact]
    public void OrphanTemporaryMissionDuplicateAndCyclicBoardsAreRejected()
    {
        var orphan = Document(out _);
        orphan.Zones.Clear();
        AssertInvalid(orphan);

        var temporary = Document(out var temporaryBoard);
        temporary.Zones[0].IsTemporaryArea = true;
        AssertInvalid(temporary);

        var mission = Document(out _);
        mission.Zones[0].AgentTaskId = "mission";
        AssertInvalid(mission);

        var duplicateBoardId = Document(out var firstBoard);
        var secondZone = Zone(Guid.NewGuid());
        duplicateBoardId.Zones.Add(secondZone);
        var secondBoard = KanbanRules.Clone(firstBoard);
        secondBoard.Id = firstBoard.Id;
        secondBoard.ProjectId = secondZone.Id;
        secondBoard.Tasks.Clear();
        duplicateBoardId.KanbanBoards.Add(secondBoard);
        AssertInvalid(duplicateBoardId);

        var duplicateProject = Document(out var initial);
        var duplicate = KanbanRules.Clone(initial);
        duplicate.Id = Guid.NewGuid();
        duplicate.Tasks.Clear();
        duplicateProject.KanbanBoards.Add(duplicate);
        AssertInvalid(duplicateProject);

        var duplicateTask = Document(out var originalBoard);
        var otherZone = Zone(Guid.NewGuid());
        duplicateTask.Zones.Add(otherZone);
        var duplicatedTask = KanbanTestData.Task("Duplicated task");
        duplicatedTask.Id = originalBoard.Tasks[0].Id;
        var otherBoard = KanbanTestData.Board(duplicatedTask);
        otherBoard.Id = Guid.NewGuid();
        otherBoard.ProjectId = otherZone.Id;
        duplicateTask.KanbanBoards.Add(otherBoard);
        AssertInvalid(duplicateTask);

        var cycle = Document(out var cyclicBoard);
        var other = KanbanTestData.Task("Other", dependencies: new[] { cyclicBoard.Tasks[0].Id });
        cyclicBoard.Tasks[0].DependencyIds.Add(other.Id);
        cyclicBoard.Tasks.Add(other);
        AssertInvalid(cycle);
    }

    [Fact]
    public void OversizedSaveDeletesTempAndLeavesPrimaryAndBackupUntouched()
    {
        var document = Document(out _);
        var store = new WorkspaceStore(PathToWorkspace);
        store.Save(document);
        string primary = File.ReadAllText(PathToWorkspace);
        const string backup = "prior backup sentinel";
        File.WriteAllText(PathToWorkspace + ".bak", backup);
        document.Items.Add(new WorkspaceItem
        {
            Title = new string('x', WorkspaceStore.MaximumFileBytes),
            ExecutablePath = @"C:\Apps\Editor.exe",
            Bounds = new WorldRect { W = 800, H = 600 }
        });

        Assert.Throws<InvalidDataException>(() => store.Save(document));
        Assert.Equal(primary, File.ReadAllText(PathToWorkspace));
        Assert.Equal(backup, File.ReadAllText(PathToWorkspace + ".bak"));
        Assert.False(File.Exists(PathToWorkspace + ".tmp"));
    }

    private WorkspaceDocument Document(out KanbanBoard board)
    {
        var zone = Zone(Guid.NewGuid());
        board = KanbanTestData.Board(KanbanTestData.Task("Original task"));
        board.ProjectId = zone.Id;
        return new WorkspaceDocument { Zones = new() { zone }, KanbanBoards = new() { board } };
    }

    private static WorkspaceZone Zone(Guid id) => new()
    {
        Id = id,
        DesktopId = Guid.NewGuid(),
        Name = "Project",
        Bounds = new WorldRect { W = 800, H = 600 }
    };

    private static void AssertInvalid(WorkspaceDocument document)
        => Assert.Throws<InvalidDataException>(() => new WorkspaceStore(Path.Combine(Path.GetTempPath(),
            "canvas-invalid-kanban-" + Guid.NewGuid().ToString("N") + ".json")).Save(document));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
