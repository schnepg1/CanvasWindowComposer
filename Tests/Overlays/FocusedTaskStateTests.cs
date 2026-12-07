using CanvasDesktop.Ai.Guidian;

namespace CanvasDesktop.Tests;

public class FocusedTaskStateTests
{
    private static readonly GuidianAccount Account = new("u1", "someone@example.com", "pro", "active");

    private static GuidianSnapshot Snapshot(GuidianConnectionState state, GuidianFocus? focus = null,
        bool stale = false, string? message = null)
        => new(state, Account, focus, message, stale);

    [Fact]
    public void ADisconnectedSessionShowsTheConnectHint()
    {
        FocusedTaskState state = FocusedTaskState.From(Snapshot(GuidianConnectionState.Disconnected));
        Assert.Equal(FocusedTaskStatus.Disconnected, state.Status);
        Assert.Equal(FocusedTaskState.DisconnectedTitle, state.Title);
        Assert.False(string.IsNullOrWhiteSpace(state.Context));
    }

    [Theory]
    [InlineData(GuidianConnectionState.Connecting)]
    [InlineData(GuidianConnectionState.Loading)]
    public void AConnectingSessionShowsLoading(GuidianConnectionState connection)
    {
        FocusedTaskState state = FocusedTaskState.From(Snapshot(connection));
        Assert.Equal(FocusedTaskStatus.Loading, state.Status);
        Assert.Equal(FocusedTaskState.LoadingTitle, state.Title);
    }

    [Fact]
    public void ASubtaskFocusShowsTheTaskAndItsMilestoneContext()
    {
        var focus = new GuidianFocus("Write the OAuth client", GuidianFocusKind.Subtask, "Connect Guidian", "Roadmap Q4");
        FocusedTaskState state = FocusedTaskState.From(Snapshot(GuidianConnectionState.Ready, focus));

        Assert.Equal(FocusedTaskStatus.Ready, state.Status);
        Assert.Equal("Write the OAuth client", state.Title);
        Assert.Equal("Connect Guidian · Roadmap Q4", state.Context);
        Assert.False(state.IsStale);
    }

    [Fact]
    public void AMilestoneFocusUsesTheRoadmapAsItsContext()
    {
        var focus = new GuidianFocus("Ship the widget", GuidianFocusKind.Milestone, "Ship the widget", "Roadmap Q4");
        FocusedTaskState state = FocusedTaskState.From(Snapshot(GuidianConnectionState.Ready, focus));

        Assert.Equal(FocusedTaskStatus.Ready, state.Status);
        Assert.Equal("Roadmap Q4", state.Context);
    }

    [Fact]
    public void NoAiFocusShowsTheEmptyStateInsteadOfAGuess()
    {
        FocusedTaskState state = FocusedTaskState.From(Snapshot(GuidianConnectionState.Ready));
        Assert.Equal(FocusedTaskStatus.Empty, state.Status);
        Assert.Equal(FocusedTaskState.EmptyTitle, state.Title);
    }

    [Fact]
    public void AnExpiredSessionAsksForReconnection()
    {
        FocusedTaskState state = FocusedTaskState.From(Snapshot(GuidianConnectionState.Expired));
        Assert.Equal(FocusedTaskStatus.Expired, state.Status);
        Assert.Equal(FocusedTaskState.ExpiredTitle, state.Title);
    }

    [Fact]
    public void AnErrorKeepsTheStaleMarkerForTheLastKnownFocus()
    {
        var focus = new GuidianFocus("Write the OAuth client", GuidianFocusKind.Subtask, "Connect Guidian", "Roadmap Q4");
        FocusedTaskState state = FocusedTaskState.From(
            Snapshot(GuidianConnectionState.Error, focus, stale: true, message: "Guidian is unreachable."));

        Assert.Equal(FocusedTaskStatus.Error, state.Status);
        Assert.True(state.IsStale);
        Assert.Equal("Guidian is unreachable.", state.Context);
    }

    [Fact]
    public void ReadyFocusIsMarkedStaleWhenTheLastRefreshFailed()
    {
        var focus = new GuidianFocus("Write the OAuth client", GuidianFocusKind.Subtask, "Connect Guidian", "Roadmap Q4");
        FocusedTaskState state = FocusedTaskState.From(Snapshot(GuidianConnectionState.Ready, focus, stale: true));
        Assert.True(state.IsStale);
    }

    [Fact]
    public void LongTitlesAreTruncatedToTheCardWidth()
    {
        string title = new('a', 400);
        var focus = new GuidianFocus(title, GuidianFocusKind.Subtask, "Milestone", "Roadmap");
        FocusedTaskState state = FocusedTaskState.From(Snapshot(GuidianConnectionState.Ready, focus));

        Assert.Equal(FocusedTaskState.MaximumTitleLength, state.Title.Length);
        Assert.EndsWith("…", state.Title);
        Assert.Equal(title, state.Tooltip);
    }
}
