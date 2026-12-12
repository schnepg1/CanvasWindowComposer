using System;
using CanvasDesktop.Agent;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Checks the collapsed-card chat summary: its formatting, its line cache and the coordinator
/// that keeps one summary per card.
/// </summary>
public class AgentCardTranscriptSummaryTests
{
    [Fact]
    public void SummaryFormatsTheLastLineStepsAndElapsedTime()
    {
        var summary = new AgentCardTranscriptSummary("  fixed the build  ", 3, TimeSpan.FromSeconds(42));

        Assert.True(summary.HasContent);
        Assert.Equal("3 steps \u00B7 42 s", summary.DetailText);
        Assert.Equal(["fixed the build", "3 steps \u00B7 42 s"], summary.ToLines());

        Assert.Equal("1 step \u00B7 1:05", new AgentCardTranscriptSummary("done", 1, TimeSpan.FromSeconds(65)).DetailText);
        Assert.Equal("No tool steps \u00B7 no timing", AgentCardTranscriptSummary.Empty.DetailText);
        Assert.False(AgentCardTranscriptSummary.Empty.HasContent);
    }

    [Fact]
    public void AnEmptyChatDrawsNoLastLine()
    {
        var summary = new AgentCardTranscriptSummary("", 0, null);

        Assert.False(summary.HasContent);
        Assert.Equal(["No tool steps \u00B7 no timing"], summary.ToLines());
    }

    [Fact]
    public void TheLineCacheRebuildsOnlyTheCardThatChanged()
    {
        var cache = new AgentCardSummaryCache();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var one = new AgentCardTranscriptSummary("one", 1, TimeSpan.FromSeconds(2));
        var two = new AgentCardTranscriptSummary("two", 2, TimeSpan.FromSeconds(3));

        cache.Lines(first, one, 1.0);
        cache.Lines(second, two, 1.0);
        Assert.Equal(2, cache.Rebuilds);

        // An unchanged summary, and an unchanged scale, reuse the strings.
        Assert.Equal(["one", "1 step \u00B7 2 s"], cache.Lines(first, one with { }, 1.0));
        Assert.Equal(2, cache.Rebuilds);

        // Only the changed card rebuilds.
        cache.Lines(first, one with { StepCount = 4 }, 1.0);
        Assert.Equal(3, cache.Rebuilds);
        Assert.Equal(["two", "2 steps \u00B7 3 s"], cache.Lines(second, two, 1.0));
        Assert.Equal(3, cache.Rebuilds);

        // A scale change is a new layout size, so the lines rebuild once.
        cache.Lines(first, one with { StepCount = 4 }, 1.5);
        Assert.Equal(4, cache.Rebuilds);
    }

    [Fact]
    public void CoordinatorPublishesAChangedSummaryOnlyOnce()
    {
        using var coordinator = new AgentCardRuntimeCoordinator(() => new MockAgentSessionManager());
        int raised = 0;
        coordinator.SummaryChanged += () => raised++;
        var card = Guid.NewGuid();
        var summary = new AgentCardTranscriptSummary("done", 2, TimeSpan.FromSeconds(3));

        coordinator.PublishSummary(card, summary);
        coordinator.PublishSummary(card, new AgentCardTranscriptSummary("done", 2, TimeSpan.FromSeconds(3)));
        Assert.Equal(1, raised);
        Assert.Equal(summary, coordinator.SummaryFor(card));

        coordinator.PublishSummary(card, summary with { StepCount = 3 });
        Assert.Equal(2, raised);

        coordinator.Forget(card);
        Assert.Null(coordinator.SummaryFor(card));
    }
}
