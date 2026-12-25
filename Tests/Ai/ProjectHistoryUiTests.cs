using System;
using System.Linq;
using System.Windows.Forms;
using CanvasDesktop.CanvasView;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class ProjectHistoryUiTests
{
    private readonly CanvasAnnotation _card = new(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
        new(0, 0), new(420, 160), AgentTaskId: "task", AgentRole: "codex");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrowseIsAvailableWhileLiveAndNeverStartsAnAgent(bool live)
    {
        bool opened = false;
        using var menu = AgentCardContextMenuBuilder.Build(_card, live, _ => { }, () => Assert.Fail(), () => { },
            () => { }, () => { }, () => { }, () => { }, conversationFolder: @"C:\Project",
            onOpenConversation: _ => Assert.Fail(), onProjectHistory: () => opened = true);
        var history = Assert.Single(menu.Items.OfType<ToolStripMenuItem>(), item => item.Text == "Chat history");
        Assert.Single(history.DropDownItems.OfType<ToolStripMenuItem>(), item => item.Text == "Project history…").PerformClick();
        Assert.True(opened);
    }

    [Fact]
    public void OnlyTheOriginalCardAndProjectCanResume()
    {
        bool Matches(CanvasAnnotation? current, string folder = @"C:\Project") =>
            OverviewManager.MatchesHistoryOwner(_card, current, @"C:\Project", folder);
        Assert.True(Matches(_card, @"\\?\C:\project\"));
        Assert.False(Matches(null));
        Assert.False(Matches(_card, @"C:\Project-two"));
        Assert.False(Matches(_card, ""));
        Assert.False(Matches(_card with { Id = Guid.NewGuid() }));
        Assert.False(Matches(_card with { DesktopId = Guid.NewGuid() }));
        Assert.False(Matches(_card with { InInventory = true }));
        Assert.False(Matches(_card with { AgentRole = "opencode" }));
    }

    [Fact]
    public void HistoryRowShowsTheSourceAndSnippetWithoutChangingResumeIdentity()
    {
        var entry = new HistoryEntry(new(_card.Id, "Research", "codex"),
            new(Guid.NewGuid().ToString(), "Title", DateTimeOffset.UtcNow), true, true, "Snippet");
        var row = new HistoryRow(entry);
        Assert.Same(entry, row.Entry);
        Assert.Contains("Research", row.Owner);
        Assert.Contains("Codex", row.Owner);
        Assert.Contains("Archived", row.Owner);
        Assert.Equal("★  Title", row.Title);
        Assert.Equal("Snippet", row.Preview);
    }
}
