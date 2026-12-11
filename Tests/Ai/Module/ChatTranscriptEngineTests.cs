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
