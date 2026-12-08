using CanvasDesktop.Agent;
using CanvasDesktop.CanvasView;
using CanvasDesktop.Overlays;

namespace CanvasDesktop.Tests;

public sealed class AgentOutputProjectionTests
{
    private static CanvasAnnotation Owner() => new(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
        new(0, 0), new(300, 150), Text: "Agent", AgentTaskId: "task", AgentRole: "codex") { AgentOutputEnabled = true };

    [Fact]
    public void CreatesAndUpdatesOutputWithoutMovingIt()
    {
        var owner = Owner();
        var first = AgentOutputProjection.Project(owner, null, "first", 10, false);
        Assert.Equal(owner.Id, first.Output.AgentOutputOwnerId);
        Assert.Equal(first.Output.Id, first.Owner.AgentOutputCardId);
        var moved = first.Output.Translate(17, 33);
        var next = AgentOutputProjection.Project(first.Owner, moved, "second", 20, false);
        Assert.Equal(first.Output.Id, next.Output.Id);
        Assert.Equal(moved.A, next.Output.A);
        Assert.Equal("second", next.Output.Text);
        Assert.Null(next.Detached);
    }

    [Fact]
    public void EditedOutputBecomesIndependentAndEarlierSessionsAreLabeled()
    {
        var first = AgentOutputProjection.Project(Owner(), null, "original", 1, false);
        var edited = first.Output with { Text = "my edit" };
        var next = AgentOutputProjection.Project(first.Owner, edited, "older result", 2, true);
        Assert.Equal("my edit", next.Detached?.Text);
        Assert.Null(next.Detached?.AgentOutputOwnerId);
        Assert.NotEqual(edited.Id, next.Output.Id);
        Assert.StartsWith("[Earlier Codex session]", next.Output.Text);
    }

    [Fact]
    public void OversizeAnswerIsMarkedAndFitsDocumentLimit()
    {
        var result = AgentOutputProjection.Project(Owner(), null, new string('x', 11000), 1, false, new string('A', 64));
        Assert.True(result.Output.Text.Length <= AnnotationDocument.MaximumTextLength);
        Assert.EndsWith("[Preview shortened. Right-click and choose Open full answer.]", result.Output.Text);
        Assert.Equal(new string('A', 64), result.Output.AgentOutputFullKey);
    }

    [Fact]
    public void FullAnswerRoundTripsAndRejectsTamperedOrUnsafeKeys()
    {
        string root = Path.Combine(Path.GetTempPath(), "canvas-answer-" + Guid.NewGuid().ToString("N"));
        var owner = Owner();
        string text = string.Concat(Enumerable.Repeat("Unicode Ω and line\n", 20000));
        try
        {
            string key = AgentOutputFiles.Store(root, owner.Id, text);
            Assert.Equal(text, AgentOutputFiles.Read(root, owner.Id, key));
            Assert.Null(AgentOutputFiles.Read(root, owner.Id, "../answer"));
            File.WriteAllText(Path.Combine(root, owner.Id.ToString("N"), "answers", key + ".txt"), "tampered");
            Assert.Null(AgentOutputFiles.Read(root, owner.Id, key));
            Assert.Equal(key, AgentOutputFiles.Store(root, owner.Id, text));
            Assert.Equal(text, AgentOutputFiles.Read(root, owner.Id, key));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void StopCandidateIsExplicitlyProvisional()
    {
        var result = AgentOutputProjection.Project(Owner(), null, "answer", 1, false, provisional: true);
        Assert.StartsWith("[Provisional answer", result.Output.Text);
    }

    [Fact]
    public void BacklogChoosesMostRecentAndDoesNotAcknowledgeUnsavedState()
    {
        var card = Guid.NewGuid();
        var old = new OverviewManager.CodexOutputItem(card, "old", "a", "one", 10);
        var latest = new OverviewManager.CodexOutputItem(card, "new", "b", "two", 20);
        Assert.Same(latest, OverviewManager.LatestOutput([latest, old]));
        Assert.False(OverviewManager.OutputSequenceSaved(20, 20, 3, 4));
        Assert.True(OverviewManager.OutputSequenceSaved(20, 20, 4, 4));
        Assert.False(OverviewManager.OutputSequenceSaved(21, 20, 4, 4));
    }
}
