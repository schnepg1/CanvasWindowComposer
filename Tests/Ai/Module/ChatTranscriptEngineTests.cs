using System.Text;
using CanvasDesktop.Ai;

namespace CanvasDesktop.Tests;

public class ChatTranscriptEngineTests
{
    [Fact]
    public void CompleteFlushesIncompleteUtf8AndPartialLineAndClosesStreaming()
    {
        var engine = new ChatTranscriptEngine();
        engine.NoteSentPrompt("q");
        engine.Feed("first\npartial ");
        engine.Feed(new byte[] { 0xC3 });
        engine.Complete();
        var assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.Equal("first\npartial \uFFFD", assistant.Text);
        Assert.False(assistant.Streaming);
    }
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void PromptStartsUserEntryAndAssistantStreams()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.BeginHistory();
        engine.Feed("banner\n");
        engine.NoteSentPrompt("hello");
        engine.Feed("world\n");

        var entries = engine.Snapshot();
        var user = Assert.Single(entries, entry => entry.Role == ChatRole.User);
        Assert.Equal("hello", user.Text);
        Assert.Equal(ChatDelivery.Pending, user.Delivery);

        var history = Assert.Single(entries, entry => entry.Role == ChatRole.History);
        Assert.Contains("banner", history.Text);

        var assistant = Assert.Single(entries, entry => entry.Role == ChatRole.Assistant);
        Assert.Contains("world", assistant.Text);
        Assert.True(assistant.Streaming);
    }

    [Fact]
    public void BusyStateCoversThePromptTheStreamAndTheToolStep()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        Assert.False(engine.IsBusy);

        engine.NoteSentPrompt("q");
        Assert.True(engine.IsBusy);
        engine.Feed("answer\n");
        engine.MarkSendResult(ChatDelivery.Accepted);
        // The prompt is delivered, but the answer still streams.
        Assert.True(engine.IsBusy);

        clock.Now += TimeSpan.FromSeconds(1);
        engine.Tick(clock.Now);
        Assert.False(engine.IsBusy);

        engine.NoteSentPrompt("second");
        engine.MarkSendResult(ChatDelivery.Accepted);
        engine.Feed("\u23FA dotnet test\n");
        // A running tool step keeps the turn busy after the prompt was delivered.
        Assert.True(engine.IsBusy);
        engine.Feed("done\n");
        // The answer after the step streams, so the turn is still busy until it closes.
        Assert.True(engine.IsBusy);
        clock.Now += TimeSpan.FromSeconds(1);
        engine.Tick(clock.Now);
        Assert.False(engine.IsBusy);
    }

    [Fact]
    public void AssistantEntryCarriesItsTurnDuration()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        clock.Now += TimeSpan.FromSeconds(2);
        engine.Feed("answer\n");
        clock.Now += TimeSpan.FromSeconds(3);
        engine.Tick(clock.Now);

        var assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.False(assistant.Streaming);
        Assert.Equal(TimeSpan.FromSeconds(5), assistant.Duration);
    }

    [Fact]
    public void CsiOscAndCarriageReturnAreCleaned()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("q");
        engine.Feed("\u001b[31mred\u001b[0m\n");
        engine.Feed("50%\r100%\n");

        var assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.Equal("red\n100%\n", assistant.Text);
    }

    [Fact]
    public void MultibyteUtf8SplitAcrossChunksIsReassembled()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("q");
        byte[] bytes = Encoding.UTF8.GetBytes("héllo\n");
        engine.Feed(bytes.AsSpan(0, 2));
        engine.Feed(bytes.AsSpan(2));

        var assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.Contains("héllo", assistant.Text);
    }

    [Fact]
    public void EchoedPromptIsSuppressed()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("do it");
        engine.Feed("> do it\n");

        Assert.DoesNotContain(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.User);
    }

    [Fact]
    public void ConservativeTracePrefixesBecomeToolEntries()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("q");
        engine.Feed("\u23FA ran a tool\n");

        var tool = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Tool);
        Assert.Contains("ran a tool", tool.Text);
        Assert.DoesNotContain(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
    }

    [Fact]
    public void TickClosesStreamingEntryAfterQuietWindow()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        engine.Feed("working\n");

        var assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.True(assistant.Streaming);

        clock.Now += TimeSpan.FromMilliseconds(100);
        engine.Tick(clock.Now);
        Assert.True(Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant).Streaming);

        clock.Now += TimeSpan.FromMilliseconds(600);
        engine.Tick(clock.Now);
        Assert.False(Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant).Streaming);
    }

    [Fact]
    public void OutputAfterQuietWindowRestartsStreamingForPartialLine()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        engine.Feed("first\n");
        clock.Now += TimeSpan.FromSeconds(1);
        engine.Tick();
        Assert.False(Assert.Single(engine.Snapshot(), e => e.Role == ChatRole.Assistant).Streaming);
        engine.Feed("later");
        Assert.True(Assert.Single(engine.Snapshot(), e => e.Role == ChatRole.Assistant).Streaming);
        engine.Tick();
        Assert.Contains("later", Assert.Single(engine.Snapshot(), e => e.Role == ChatRole.Assistant).Text);
    }

    [Fact]
    public void OverflowMarksEntryTruncatedAndAddsSystemNotice()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("q");
        engine.Feed(new string('a', 300_000) + "\n");

        var assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.True(assistant.Truncated);
        Assert.True(assistant.Text.Length <= 256 * 1024);
        Assert.Contains(engine.Snapshot(), entry => entry.Role == ChatRole.System
            && entry.Text.Contains("truncated", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EntryCountCapReservesTruncationNotice()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        for (int i = 0; i < 1000; i++) engine.NoteSentPrompt("q");
        var entries = engine.Snapshot();
        Assert.True(entries.Count <= 1000);
        Assert.Contains(entries, e => e.Role == ChatRole.System && e.Truncated && e.Text.Contains("truncated"));
    }

    [Fact]
    public void PromptAtTheEntryCapIsRecordedAfterTheTranscriptResets()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        // Fill the transcript to one entry below the cap, so the tested prompt is the
        // one that lands on the boundary and would be dropped without the resume path.
        for (int i = 0; i < 999; i++) engine.NoteSentPrompt("q");
        Assert.DoesNotContain(engine.Snapshot(), e => e.Truncated);

        engine.NoteSentPrompt("prompt at the cap");

        var entries = engine.Snapshot();
        Assert.Contains(entries, e => e.Role == ChatRole.User && e.Text == "prompt at the cap");
        Assert.Contains(entries, e => e.Role == ChatRole.System && e.Text.Contains("cleared"));
        Assert.True(entries.Count <= 1000);
    }

    [Fact]
    public void PromptAfterAPendingLineHitsTheCapIsRecorded()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        for (int i = 0; i < 999; i++) engine.NoteSentPrompt("q");
        engine.Feed("partial line without newline");

        engine.NoteSentPrompt("late prompt");
        engine.Feed("late response\n");

        var entries = engine.Snapshot();
        Assert.Contains(entries, e => e.Role == ChatRole.User && e.Text == "late prompt");
        Assert.Contains(entries, e => e.Role == ChatRole.Assistant && e.Text.Contains("late response"));
        Assert.True(entries.Count <= 1000);
        Assert.All(entries, e => Assert.True(e.Text.Length <= 256 * 1024));
    }

    [Fact]
    public void PromptAfterTruncationResumesWithinCaps()
    {
        var engine = new ChatTranscriptEngine();
        engine.NoteSentPrompt("old");
        engine.Feed(new string('x', 300_000) + "\n");
        Assert.Contains(engine.Snapshot(), e => e.Truncated);

        engine.NoteSentPrompt("new prompt");
        engine.Feed("new response\n");

        var entries = engine.Snapshot();
        Assert.Contains(entries, e => e.Role == ChatRole.System && e.Text.Contains("cleared"));
        Assert.Contains(entries, e => e.Role == ChatRole.User && e.Text == "new prompt");
        Assert.Contains(entries, e => e.Role == ChatRole.Assistant && e.Text.Contains("new response"));
        Assert.True(entries.Count <= 1000);
        Assert.All(entries, e => Assert.True(e.Text.Length <= 256 * 1024));
        Assert.True(entries.Sum(e => e.Text.Length) <= 4 * 1024 * 1024);
    }

    [Fact]
    public void TotalCapIncludesRawEntriesAndReservesTruncationNotice()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        for (int i = 0; i < 20; i++) engine.AppendSystem(new string('x', 256 * 1024));
        var entries = engine.Snapshot();
        Assert.True(entries.Sum(e => e.Text.Length) <= 4 * 1024 * 1024);
        Assert.Contains(entries, e => e.Role == ChatRole.System && e.Truncated && e.Text.Contains("truncated"));
    }

    [Fact]
    public void OversizedRawEntryIsTruncatedAtEntryCap()
    {
        var engine = new ChatTranscriptEngine();
        engine.AppendSystem(new string('x', 300_000));

        var entries = engine.Snapshot();
        var raw = Assert.Single(entries, e => e.Text.StartsWith("xxx"));
        Assert.Equal(256 * 1024, raw.Text.Length);
        Assert.True(raw.Truncated);
        Assert.Contains(entries, e => e.Text.Contains("truncated"));
    }

    [Fact]
    public void ResetClearsEntriesAndEmitsResetDelta()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("q");
        engine.Feed("x\n");
        engine.DrainDeltas();

        engine.Reset();

        Assert.Empty(engine.Snapshot());
        Assert.Contains(engine.DrainDeltas(), delta => delta.Kind == ChatTranscriptChangeKind.Reset);
    }

    [Fact]
    public void DeliveryResultUpdatesUserEntryAndSurfacesFailure()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("q");
        engine.MarkSendResult(ChatDelivery.Rejected, "The agent rejected the prompt.");

        var user = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.User);
        Assert.Equal(ChatDelivery.Rejected, user.Delivery);
        Assert.Contains(engine.Snapshot(), entry => entry.Role == ChatRole.System
            && entry.Text.Contains("rejected", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HistoryBeforeTheFirstPromptIsOneEntry()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.BeginHistory();
        engine.Feed("first\nsecond\n");

        var history = Assert.Single(engine.Snapshot());
        Assert.Equal(ChatRole.History, history.Role);
        Assert.Equal("first\nsecond\n", history.Text);
    }

    [Fact]
    public void DrainDeltasReturnsUpsertsSinceTheLastDrain()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("q");

        var deltas = engine.DrainDeltas();
        Assert.Contains(deltas, delta => delta.Entry is { Role: ChatRole.User });
        Assert.Empty(engine.DrainDeltas());
    }

    [Fact]
    public void ToolStepStaysRunningUntilTheAnswerStartsAndThenHasADuration()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        clock.Now += TimeSpan.FromSeconds(2);
        engine.Feed("\u23FA running tests\n");

        var step = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Tool);
        Assert.Equal(ChatToolStepState.Running, step.ToolState);
        Assert.Equal(clock.Now, step.StartedAt);
        Assert.Null(step.CompletedAt);
        Assert.Null(step.Duration);

        clock.Now += TimeSpan.FromSeconds(3);
        engine.Feed("all tests passed\n");

        step = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Tool);
        Assert.Equal(ChatToolStepState.Done, step.ToolState);
        Assert.Equal(TimeSpan.FromSeconds(3), step.Duration);
    }

    [Fact]
    public void AToolStepThatNeverEndsStaysRunning()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        engine.Feed("\u23FA long running tool\n");

        clock.Now += TimeSpan.FromHours(1);
        engine.Tick(clock.Now);

        var step = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Tool);
        Assert.Equal(ChatToolStepState.Running, step.ToolState);
        Assert.Null(step.CompletedAt);
    }

    [Fact]
    public void AFailedToolStepIsMarkedFailed()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        engine.Feed("\u2717 build failed\n");
        engine.Feed("the answer\n");

        var step = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Tool);
        Assert.Equal(ChatToolStepState.Failed, step.ToolState);
        Assert.NotNull(step.CompletedAt);
    }

    [Fact]
    public void CompleteClosesAnOpenToolStep()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        engine.Feed("\u23FA tool output\n");

        engine.Complete();

        var step = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Tool);
        Assert.Equal(ChatToolStepState.Done, step.ToolState);
        Assert.NotNull(step.Duration);
    }

    [Fact]
    public void ACancelledToolStepIsNotRecordedAsDone()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        clock.Now += TimeSpan.FromSeconds(2);
        engine.Feed("\u23FA running tests\n");

        clock.Now += TimeSpan.FromSeconds(5);
        engine.Cancel();

        var step = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Tool);
        Assert.Equal(ChatToolStepState.Cancelled, step.ToolState);
        Assert.Equal(TimeSpan.FromSeconds(5), step.Duration);
    }

    [Fact]
    public void ToolOutputProducesFileChangesOnlyForTheCurrentTurn()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("q");
        engine.Feed("\u23FA apply patch\n");
        // The diff lines carry no tool prefix, so they land in the answer and are read when it
        // finishes. A tool step reads its own text when it closes.
        engine.Feed("+++ b/src/App.cs\n");
        engine.Feed("@@ -1 +1 @@\n");
        engine.Feed("-old\n");
        engine.Feed("+new\n");
        clock.Now += TimeSpan.FromSeconds(1);
        engine.Tick(clock.Now);

        var change = Assert.Single(engine.CurrentTurnFileChanges());
        Assert.Equal("src/App.cs", change.Path);
        Assert.Equal(1, change.Insertions);
        Assert.Equal(1, change.Deletions);

        engine.NoteSentPrompt("next turn");
        Assert.Empty(engine.CurrentTurnFileChanges());
    }

    [Fact]
    public void TruncateFromDropsTheNamedEntryAndEveryLaterEntry()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("first");
        engine.Feed("first answer\n");
        engine.NoteSentPrompt("second");
        engine.Feed("second answer\n");
        var secondPrompt = engine.Snapshot().Last(entry => entry.Role == ChatRole.User);

        Assert.True(engine.TruncateFrom(secondPrompt.Id));

        var entries = engine.Snapshot();
        Assert.DoesNotContain(entries, entry => entry.Text.Contains("second"));
        Assert.Contains(entries, entry => entry.Role == ChatRole.User && entry.Text == "first");
        Assert.Contains(entries, entry => entry.Role == ChatRole.Assistant && entry.Text.Contains("first answer"));
        Assert.Contains(engine.DrainDeltas(), delta => delta.Kind == ChatTranscriptChangeKind.Remove);

        engine.Feed("after truncation\n");
        Assert.Contains(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant
            && entry.Text.Contains("after truncation"));
    }

    [Fact]
    public void TruncateFromAnUnknownEntryChangesNothing()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("q");
        int before = engine.Snapshot().Count;

        Assert.False(engine.TruncateFrom(Guid.NewGuid()));

        Assert.Equal(before, engine.Snapshot().Count);
    }

    [Fact]
    public void MarkSupersededAndFindPrecedingPromptSupportRetry()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("ask");
        engine.Feed("answer\n");
        var answer = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);

        Assert.Equal("ask", engine.FindPrecedingPrompt(answer.Id));
        engine.MarkSuperseded(answer.Id);

        Assert.True(Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant).Superseded);
        Assert.Null(engine.FindPrecedingPrompt(Guid.NewGuid()));
    }

    [Fact]
    public void ForkTranscriptCarriesThePrefixUpToTheEntry()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("fix the build");
        engine.Feed("looking at it\n");
        engine.NoteSentPrompt("and the tests");
        engine.Feed("tests next\n");
        var firstAnswer = engine.Snapshot().First(entry => entry.Role == ChatRole.Assistant);

        string prefix = engine.ForkTranscript(firstAnswer.Id);

        Assert.Contains("User: fix the build", prefix);
        Assert.Contains("Assistant: looking at it", prefix);
        Assert.DoesNotContain("and the tests", prefix);
        Assert.Empty(engine.ForkTranscript(Guid.NewGuid()));
    }

    [Fact]
    public void PendingCommandIsRecordedForTheApprovalCardOnly()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());
        engine.NoteSentPrompt("run it");

        engine.MarkSendResult(ChatDelivery.ConfirmationRequired, "Delivery could not be confirmed.", "rm -rf build");

        var user = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.User);
        Assert.Equal(ChatDelivery.ConfirmationRequired, user.Delivery);
        Assert.Equal("rm -rf build", user.PendingCommand);
    }

    [Fact]
    public void AppendFileDiffAddsADiffBlock()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());

        engine.AppendFileDiff("src/App.cs", "@@ -1 +1 @@\n-old\n+new");

        var entry = Assert.Single(engine.Snapshot(), e => e.Role == ChatRole.FileDiff);
        Assert.Contains("```diff", entry.Text);
        Assert.Contains("Changes in src/App.cs", entry.Text);
    }

    [Fact]
    public void AppendFileDiffReplacesTheSamePathInsteadOfDuplicatingIt()
    {
        var engine = new ChatTranscriptEngine(new FakeClock());

        engine.AppendFileDiff("src/App.cs", "@@ -1 +1 @@\n-old\n+new");
        engine.AppendFileDiff("src/App.cs", "@@ -1 +1 @@\n-old\n+newer");

        var entry = Assert.Single(engine.Snapshot(), e => e.Role == ChatRole.FileDiff);
        Assert.Contains("+newer", entry.Text);
    }

    [Fact]
    public void CursorAddressedTuiOutputMirrorsScreenAndUpdatesStatusInPlace()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.SetGrid(40, 6);
        engine.BeginHistory();
        // Attach history: alternate screen, clear, then the visible history rows.
        engine.Feed("\u001b[?1049h\u001b[H\u001b[2J\u001b[2mold history\u001b[0m"
            + "\u001b[2;1H\u203A Ask Codex to do anything\r\n");

        engine.NoteSentPrompt("fix it");
        // The TUI draws the prompt and the live status line with cursor positions only.
        engine.Feed("\u001b[2;1H\u001b[2K\u203A fix it"
            + "\u001b[3;1HWorking (1m 01s)"
            + "\u001b[4;1H\u203A Ask Codex to do anything");

        var entries = engine.Snapshot();
        var history = Assert.Single(entries, entry => entry.Role == ChatRole.History);
        Assert.Contains("old history", history.Text);
        var user = Assert.Single(entries, entry => entry.Role == ChatRole.User);
        Assert.Equal("fix it", user.Text);
        var assistant = Assert.Single(entries, entry => entry.Role == ChatRole.Assistant);
        Assert.Contains("Working (1m 01s)", assistant.Text);
        Assert.DoesNotContain("Ask Codex", assistant.Text);
        Assert.True(assistant.Streaming);

        // A later in-place redraw of two digits replaces the line; it never appends.
        engine.Feed("\u001b[3;1HWorking (1m 21s)");
        assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.Equal("Working (1m 21s)", assistant.Text);

        // The answer replaces the status line in the same row.
        engine.Feed("\u001b[3;1H\u001b[2KAnswer line");
        assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.Equal("Answer line", assistant.Text);

        clock.Now += TimeSpan.FromSeconds(1);
        engine.Tick(clock.Now);
        Assert.False(Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant).Streaming);
    }

    [Fact]
    public void RedrawnHistoryReplacesInsteadOfDuplicating()
    {
        var engine = new ChatTranscriptEngine();
        engine.BeginHistory();
        engine.Feed("\u001b[?1049h\u001b[H\u001b[2Jfirst row\r\nsecond row\r\n");
        var first = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.History).Text;
        Assert.Contains("first row", first);
        Assert.Contains("second row", first);

        engine.Feed("\u001b[H\u001b[2Jfirst row\r\nsecond row\r\nthird row\r\n");
        var history = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.History);
        Assert.Equal(1, CountOf(history.Text, "first row"));
        Assert.Equal(1, CountOf(history.Text, "second row"));
        Assert.Contains("third row", history.Text);
    }

    [Fact]
    public void PendingPartialLineFlushesWhenItIsNotThePromptEcho()
    {
        var clock = new FakeClock();
        var engine = new ChatTranscriptEngine(clock);
        engine.NoteSentPrompt("do it");
        engine.Feed("thinking");
        clock.Now += TimeSpan.FromMilliseconds(200);
        engine.Tick(clock.Now);

        var assistant = Assert.Single(engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);
        Assert.Contains("thinking", assistant.Text);
    }

    private static int CountOf(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, System.StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    [Fact]
    public void MarkdownParsesFencedAndInlineCode()
    {
        var blocks = ChatMarkdown.Parse("Use `code` here.\n```cs\nvar x = 1;\n```");

        Assert.Equal(2, blocks.Count);
        Assert.Equal(ChatBlockKind.Paragraph, blocks[0].Kind);
        Assert.Contains(blocks[0].Inlines!, span => span.IsCode && span.Text == "code");
        Assert.Equal(ChatBlockKind.Code, blocks[1].Kind);
        Assert.Equal("cs", blocks[1].Language);
        Assert.Equal("var x = 1;", blocks[1].Text);
    }
}
