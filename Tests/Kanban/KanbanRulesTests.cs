using System.Text.Json;

namespace CanvasDesktop.Tests;

public class KanbanRulesTests
{
    public static IEnumerable<object[]> AllStatusPairs()
    {
        foreach (KanbanTaskStatus current in Enum.GetValues<KanbanTaskStatus>())
            foreach (KanbanTaskStatus target in Enum.GetValues<KanbanTaskStatus>())
                yield return new object[] { current, target };
    }

    [Theory]
    [MemberData(nameof(AllStatusPairs))]
    public void TransitionMatrixCoversEveryCurrentAndTargetPair(KanbanTaskStatus current, KanbanTaskStatus target)
    {
        var expected = current switch
        {
            KanbanTaskStatus.Backlog => new[] { KanbanTaskStatus.Ready, KanbanTaskStatus.Blocked, KanbanTaskStatus.Archived },
            KanbanTaskStatus.Ready => new[] { KanbanTaskStatus.Backlog, KanbanTaskStatus.Review, KanbanTaskStatus.Blocked, KanbanTaskStatus.Archived },
            KanbanTaskStatus.Running => Array.Empty<KanbanTaskStatus>(),
            KanbanTaskStatus.Review => new[] { KanbanTaskStatus.Ready, KanbanTaskStatus.Done, KanbanTaskStatus.Blocked, KanbanTaskStatus.Archived },
            KanbanTaskStatus.Done => new[] { KanbanTaskStatus.Review, KanbanTaskStatus.Archived },
            KanbanTaskStatus.Blocked => new[] { KanbanTaskStatus.Backlog, KanbanTaskStatus.Ready, KanbanTaskStatus.Archived },
            KanbanTaskStatus.Archived => new[] { KanbanTaskStatus.Backlog },
            _ => throw new ArgumentOutOfRangeException(nameof(current))
        };
        Assert.Equal(expected, KanbanRules.AllowedTransitions(current));
        Assert.Equal(expected.Contains(target), KanbanRules.AllowedTransitions(current).Contains(target));
    }

    [Fact]
    public void SchemaControlsTieBreakingWithoutMutatingSavedOrder()
    {
        var first = KanbanTestData.Task("First", id: Guid.Parse("10000000-0000-0000-0000-000000000001"));
        var second = KanbanTestData.Task("Second", id: Guid.Parse("10000000-0000-0000-0000-000000000002"));
        var board = KanbanTestData.Board(second, first);
        Assert.Equal(first.Id, KanbanRules.ToView(board)!.Tasks[0].Id);
        board.SchemaVersion = KanbanRules.OrderedBoardSchemaVersion;
        Assert.Equal(second.Id, KanbanRules.ToView(KanbanRules.Clone(board))!.Tasks[0].Id);
        board.SchemaVersion++;
        AssertInvalid(board);
    }

    [Fact]
    public void ValidBoardUsesStableStringStatusSerialization()
    {
        var board = KanbanTestData.Board(KanbanTestData.Task("One", KanbanTaskStatus.Review));
        Assert.True(KanbanRules.TryValidate(board, out var error), error);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(board));
        var task = json.RootElement.GetProperty("Tasks")[0];
        Assert.Equal("Review", task.GetProperty("Status").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("SchemaVersion").GetInt32());
    }

    [Fact]
    public void ValidationRejectsInvalidIdentityListsTitlesDescriptionsAndTimestamps()
    {
        AssertInvalid(null);
        var wrongSchema = KanbanTestData.Board(); wrongSchema.SchemaVersion = 0; AssertInvalid(wrongSchema);
        AssertInvalid(new KanbanBoard { Id = Guid.Empty, ProjectId = Guid.NewGuid() });
        AssertInvalid(new KanbanBoard { ProjectId = Guid.Empty });
        var nullTasks = KanbanTestData.Board(); nullTasks.Tasks = null!; AssertInvalid(nullTasks);
        var duplicate = KanbanTestData.Board(); var task = KanbanTestData.Task("One"); duplicate.Tasks.Add(task); duplicate.Tasks.Add(task); AssertInvalid(duplicate);
        foreach (var title in new[] { "", " ", new string('x', 201) })
        { var board = KanbanTestData.Board(KanbanTestData.Task(title)); AssertInvalid(board); }
        var nullDescription = KanbanTestData.Board(KanbanTestData.Task("One")); nullDescription.Tasks[0].Description = null!; AssertInvalid(nullDescription);
        var longDescription = KanbanTestData.Board(KanbanTestData.Task("One")); longDescription.Tasks[0].Description = new string('x', 32001); AssertInvalid(longDescription);
        var undefinedStatus = KanbanTestData.Board(KanbanTestData.Task("One")); undefinedStatus.Tasks[0].Status = (KanbanTaskStatus)99; AssertInvalid(undefinedStatus);
        var defaultCreated = KanbanTestData.Board(KanbanTestData.Task("One")); defaultCreated.Tasks[0].CreatedAtUtc = default; AssertInvalid(defaultCreated);
        var offset = KanbanTestData.Board(KanbanTestData.Task("One")); offset.Tasks[0].CreatedAtUtc = offset.Tasks[0].CreatedAtUtc.ToOffset(TimeSpan.FromHours(2)); AssertInvalid(offset);
        var reversed = KanbanTestData.Board(KanbanTestData.Task("One")); reversed.Tasks[0].UpdatedAtUtc = reversed.Tasks[0].CreatedAtUtc.AddTicks(-1); AssertInvalid(reversed);
        var tooMany = KanbanTestData.Board(Enumerable.Range(0, KanbanRules.MaximumTasksPerBoard + 1).Select(i => KanbanTestData.Task("Task " + i)).ToArray()); AssertInvalid(tooMany);
    }

    [Fact]
    public void ValidationRejectsInvalidDependencyListsAndAllCycleShapes()
    {
        var nullList = KanbanTestData.Board(KanbanTestData.Task("One")); nullList.Tasks[0].DependencyIds = null!; AssertInvalid(nullList);
        var self = KanbanTestData.Board(KanbanTestData.Task("One")); self.Tasks[0].DependencyIds.Add(self.Tasks[0].Id); AssertInvalid(self);
        var missing = KanbanTestData.Board(KanbanTestData.Task("One")); missing.Tasks[0].DependencyIds.Add(Guid.NewGuid()); AssertInvalid(missing);
        var empty = KanbanTestData.Board(KanbanTestData.Task("One")); empty.Tasks[0].DependencyIds.Add(Guid.Empty); AssertInvalid(empty);
        var duplicate = KanbanTestData.Board(KanbanTestData.Task("One"), KanbanTestData.Task("Two"));
        duplicate.Tasks[0].DependencyIds.Add(duplicate.Tasks[1].Id); duplicate.Tasks[0].DependencyIds.Add(duplicate.Tasks[1].Id); AssertInvalid(duplicate);
        var unsorted = KanbanTestData.Board(KanbanTestData.Task("One"), KanbanTestData.Task("Two"), KanbanTestData.Task("Three"));
        var ids = unsorted.Tasks.Skip(1).Select(task => task.Id).OrderBy(id => id).ToArray();
        unsorted.Tasks[0].DependencyIds.AddRange(ids.Reverse()); AssertInvalid(unsorted);

        var indirect = KanbanTestData.Board(KanbanTestData.Task("A"), KanbanTestData.Task("B"), KanbanTestData.Task("C"));
        indirect.Tasks[0].DependencyIds.Add(indirect.Tasks[1].Id);
        indirect.Tasks[1].DependencyIds.Add(indirect.Tasks[2].Id);
        indirect.Tasks[2].DependencyIds.Add(indirect.Tasks[0].Id);
        AssertInvalid(indirect);

        var tooManyDependencies = KanbanTestData.Board(KanbanTestData.Task("One"));
        tooManyDependencies.Tasks[0].DependencyIds.AddRange(Enumerable.Range(0, 65).Select(_ => Guid.NewGuid()));
        AssertInvalid(tooManyDependencies);
    }

    [Fact]
    public void CloneAndViewsAreDeepDetachedAndReadOnly()
    {
        var prerequisite = KanbanTestData.Task("Prerequisite", KanbanTaskStatus.Done);
        var task = KanbanTestData.Task("Dependent", dependencies: new[] { prerequisite.Id });
        var board = KanbanTestData.Board(task, prerequisite);
        var clone = KanbanRules.Clone(board);
        clone.Tasks[0].Title = "Changed";
        clone.Tasks[0].DependencyIds.Clear();
        Assert.Equal("Dependent", board.Tasks[0].Title);
        Assert.Equal(prerequisite.Id, Assert.Single(board.Tasks[0].DependencyIds));

        var view = KanbanRules.ToView(board)!;
        Assert.Throws<NotSupportedException>(() => ((IList<Guid>)view.Tasks.Single(item => item.Id == task.Id).DependencyIds)[0] = Guid.NewGuid());
        Assert.Throws<NotSupportedException>(() => ((IList<KanbanTaskView>)view.Tasks).Clear());
        clone.Tasks[0].DependencyIds.Add(prerequisite.Id);
        Assert.Equal("Dependent", view.Tasks.Single(item => item.Id == task.Id).Title);
        Assert.Null(KanbanRules.ToView(null));
    }

    [Fact]
    public void ViewsSortByStatusCreationAndIdAndCalculateUnmetDependencies()
    {
        var early = KanbanTestData.Utc.AddHours(-2);
        var done = KanbanTestData.Task("Done", KanbanTaskStatus.Done, Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var review = KanbanTestData.Task("Review", KanbanTaskStatus.Review);
        var first = KanbanTestData.Task("First", KanbanTaskStatus.Backlog, Guid.Parse("00000000-0000-0000-0000-000000000001"));
        first.CreatedAtUtc = first.UpdatedAtUtc = early;
        var dependent = KanbanTestData.Task("Dependent", KanbanTaskStatus.Ready, dependencies: new[] { done.Id, review.Id });
        var view = KanbanRules.ToView(KanbanTestData.Board(review, dependent, done, first))!;
        Assert.Equal(new[] { first.Id, dependent.Id, review.Id, done.Id }, view.Tasks.Select(task => task.Id));
        Assert.Equal(new[] { review.Id }, view.Tasks.Single(task => task.Id == dependent.Id).UnmetDependencyIds);
        var missing = KanbanTestData.Task("Missing prerequisite", dependencies: new[] { Guid.NewGuid() });
        var missingBoard = KanbanTestData.Board(missing);
        Assert.Equal(missing.DependencyIds, KanbanRules.UnmetDependencies(missingBoard, missing));
    }

    [Theory]
    [InlineData(KanbanTaskStatus.Backlog)]
    [InlineData(KanbanTaskStatus.Ready)]
    [InlineData(KanbanTaskStatus.Running)]
    [InlineData(KanbanTaskStatus.Review)]
    [InlineData(KanbanTaskStatus.Blocked)]
    [InlineData(KanbanTaskStatus.Archived)]
    public void EveryNonDonePrerequisiteIsUnmet(KanbanTaskStatus status)
    {
        var prerequisite = KanbanTestData.Task("Prerequisite", status);
        var dependent = KanbanTestData.Task("Dependent", dependencies: new[] { prerequisite.Id });
        var board = KanbanTestData.Board(dependent, prerequisite);
        Assert.Equal(new[] { prerequisite.Id }, KanbanRules.UnmetDependencies(board, dependent));
    }

    private static void AssertInvalid(KanbanBoard? board) => Assert.False(KanbanRules.TryValidate(board, out _));
}

internal static class KanbanTestData
{
    internal static readonly DateTimeOffset Utc = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    internal static KanbanBoard Board(params KanbanTask[] tasks) => new()
    {
        Id = Guid.Parse("10000000-0000-0000-0000-000000000001"),
        ProjectId = Guid.Parse("20000000-0000-0000-0000-000000000001"),
        Tasks = tasks.ToList()
    };

    internal static KanbanTask Task(
        string title,
        KanbanTaskStatus status = KanbanTaskStatus.Backlog,
        Guid? id = null,
        IEnumerable<Guid>? dependencies = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Title = title,
        Description = "Description",
        Status = status,
        DependencyIds = dependencies?.OrderBy(value => value).ToList() ?? new List<Guid>(),
        CreatedAtUtc = Utc,
        UpdatedAtUtc = Utc
    };
}
