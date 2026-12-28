using System;
using System.IO;

namespace CanvasDesktop.Tests;

public sealed class KanbanAgentLinkStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "KanbanLinkStoreTests-" + Guid.NewGuid().ToString("N"));

    public KanbanAgentLinkStoreTests() => Directory.CreateDirectory(_dir);

    private string NewPath() => Path.Combine(_dir, "links-" + Guid.NewGuid().ToString("N") + ".json");

    [Fact]
    public void UpsertSaveReloadGetByCardAndRemove_RoundTrip()
    {
        string path = NewPath();
        var cardId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var link = new KanbanAgentLink(
            taskId, projectId, cardId,
            new KanbanSessionLink("core-1", "t1", 123456789UL, "command-code"),
            "C:\\wt\\agent-task", "agent/task", Guid.NewGuid(),
            "programmer", "Running", "Implemented P2.", DateTimeOffset.UtcNow);

        var store = new KanbanAgentLinkStore(path);
        store.Upsert(link);
        Assert.True(store.Save());
        Assert.True(File.Exists(path));

        var reloaded = new KanbanAgentLinkStore(path);
        Assert.Null(reloaded.Status);
        Assert.Single(reloaded.All);

        KanbanAgentLink? got = reloaded.Get(taskId);
        Assert.NotNull(got);
        Assert.Equal(projectId, got!.ProjectId);
        Assert.Equal(cardId, got.AgentCardId);
        Assert.Equal("agent/task", got.Branch);
        Assert.Equal("programmer", got.Role);
        Assert.Equal("Running", got.Status);
        Assert.Equal("Implemented P2.", got.LastNote);
        Assert.NotNull(got.Session);
        Assert.Equal("core-1", got.Session!.CoreId);
        Assert.Equal("t1", got.Session.Address);
        Assert.Equal(123456789UL, got.Session.CreatedMilliseconds);
        Assert.Equal("command-code", got.Session.ProfileId);

        Assert.Equal(taskId, reloaded.GetByCard(cardId)?.TaskId);

        Assert.True(reloaded.Remove(taskId));
        Assert.True(reloaded.Save());

        var afterRemove = new KanbanAgentLinkStore(path);
        Assert.Null(afterRemove.Get(taskId));
        Assert.Null(afterRemove.GetByCard(cardId));
        Assert.Empty(afterRemove.All);
    }

    [Fact]
    public void CorruptFile_IsPreservedAndStoreStaysReadOnly()
    {
        string path = NewPath();
        const string corrupt = "{ this is not valid json ";
        File.WriteAllText(path, corrupt);

        var store = new KanbanAgentLinkStore(path);

        Assert.NotNull(store.Status);
        Assert.Empty(store.All);
        Assert.False(store.Save()); // must not overwrite the preserved corrupt file
        Assert.Equal(corrupt, File.ReadAllText(path));
    }

    [Fact]
    public void UnsupportedVersion_IsRejectedAndFilePreserved()
    {
        string path = NewPath();
        File.WriteAllText(path, "{\"version\":2,\"links\":[]}");

        var store = new KanbanAgentLinkStore(path);

        Assert.NotNull(store.Status);
        Assert.Empty(store.All);
        Assert.False(store.Save());
        Assert.Contains("\"version\":2", File.ReadAllText(path));
    }

    [Fact]
    public void DuplicateTaskId_FailsValidationAndKeepsStoreEmpty()
    {
        string path = NewPath();
        var id = Guid.NewGuid();
        string json =
            "{\"version\":1,\"links\":[" +
            $"{{\"taskId\":\"{id}\",\"projectId\":\"{Guid.NewGuid()}\",\"updatedAtUtc\":\"2026-12-27T10:00:00Z\"}}," +
            $"{{\"taskId\":\"{id}\",\"projectId\":\"{Guid.NewGuid()}\",\"updatedAtUtc\":\"2026-12-27T10:01:00Z\"}}" +
            "]}";
        File.WriteAllText(path, json);

        var store = new KanbanAgentLinkStore(path);

        Assert.NotNull(store.Status);
        Assert.Empty(store.All);
        Assert.False(store.Save());
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
