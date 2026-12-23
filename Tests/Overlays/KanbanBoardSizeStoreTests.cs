namespace CanvasDesktop.Tests;

public sealed class KanbanBoardSizeStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kanban-board-sizes-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_folder, "kanban-board-sizes.json");
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    [Fact]
    public void BoardSizesStayPerProjectAcrossReload()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var store = new KanbanBoardSizeStore(FilePath);
        Assert.False(store.TryGet(first, out _));
        Assert.False(File.Exists(FilePath));
        Assert.True(store.Set(first, new KanbanInlineSize(900, 420)));
        Assert.True(store.Set(second, new KanbanInlineSize(640, 260)));
        Assert.True(store.Save());

        store = new KanbanBoardSizeStore(FilePath);
        Assert.True(store.TryGet(first, out var firstSize));
        Assert.Equal(new KanbanInlineSize(900, 420), firstSize);
        Assert.True(store.TryGet(second, out var secondSize));
        Assert.Equal(new KanbanInlineSize(640, 260), secondSize);
        Assert.False(store.TryGet(Guid.NewGuid(), out _));

        Assert.True(store.Set(first, new KanbanInlineSize(1200, 500)));
        Assert.True(store.Save());
        Assert.True(new KanbanBoardSizeStore(FilePath).TryGet(first, out var replaced));
        Assert.Equal(new KanbanInlineSize(1200, 500), replaced);
    }

    [Fact]
    public void UnchangedSizeAndSaveDoNotCreateAFile()
    {
        var store = new KanbanBoardSizeStore(FilePath);
        Assert.True(store.Save());
        Assert.False(File.Exists(FilePath));
        var project = Guid.NewGuid();
        Assert.True(store.Set(project, new KanbanInlineSize(720, 320)));
        Assert.True(store.Save());
        Assert.True(File.Exists(FilePath));
        Assert.True(store.Set(project, new KanbanInlineSize(720, 320)));
        Assert.True(store.Save());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"Version\":2,\"Boards\":[]}")]
    [InlineData("{\"Version\":1,\"Boards\":[null]}")]
    [InlineData("{\"Version\":1,\"Boards\":[{\"ProjectId\":\"00000000-0000-0000-0000-000000000001\",\"Width\":10,\"Height\":300}]}")]
    [InlineData("{\"Version\":1,\"Boards\":[{\"ProjectId\":\"00000000-0000-0000-0000-000000000001\",\"Width\":900,\"Height\":300},{\"ProjectId\":\"00000000-0000-0000-0000-000000000001\",\"Width\":800,\"Height\":300}]}")]
    public void InvalidOrFutureFileIsPreservedAndSessionSizesStillWork(string content)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, content);
        var store = new KanbanBoardSizeStore(FilePath);
        Assert.NotNull(store.Status);
        Assert.False(store.TryGet(Guid.Empty, out _));
        Assert.True(store.Set(Guid.Empty, new KanbanInlineSize(900, 400)));
        Assert.False(store.Save());
        Assert.Equal(content, File.ReadAllText(FilePath));
        Assert.True(store.TryGet(Guid.Empty, out var sessionSize));
        Assert.Equal(new KanbanInlineSize(900, 400), sessionSize);
    }

    [Fact]
    public void FailedSaveKeepsTheSessionSizeAndCanBeRetried()
    {
        Directory.CreateDirectory(FilePath); // A directory cannot be replaced by a size file.
        var store = new KanbanBoardSizeStore(FilePath);
        var project = Guid.NewGuid();
        Assert.True(store.Set(project, new KanbanInlineSize(880, 360)));
        Assert.False(store.Save());
        Assert.NotNull(store.Status);
        Assert.True(store.TryGet(project, out var sessionSize));
        Assert.Equal(new KanbanInlineSize(880, 360), sessionSize);
        Directory.Delete(FilePath);
        Assert.True(store.Save());
        Assert.Null(store.Status);
        Assert.True(new KanbanBoardSizeStore(FilePath).TryGet(project, out var restored));
        Assert.Equal(new KanbanInlineSize(880, 360), restored);
    }

    [Theory]
    [InlineData(double.NaN, 300)]
    [InlineData(900, double.PositiveInfinity)]
    [InlineData(KanbanInlineLayout.MinimumBoardWidth - 1, 300)]
    [InlineData(900, KanbanInlineLayout.MinimumBoardHeight - 1)]
    public void InvalidSizeNeverEntersMemoryOrDisk(double width, double height)
    {
        var store = new KanbanBoardSizeStore(FilePath);
        Assert.False(store.Set(Guid.Empty, new KanbanInlineSize(width, height)));
        Assert.NotNull(store.Status);
        Assert.False(store.TryGet(Guid.Empty, out _));
        Assert.False(File.Exists(FilePath));
    }
}
