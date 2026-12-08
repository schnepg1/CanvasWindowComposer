namespace CanvasDesktop.Tests;

public class GuidianRefreshPolicyTests
{
    [Fact]
    public void AutomaticRefreshWaitsAfterEitherAttemptOrSuccessfulConnection()
    {
        var now = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
        Assert.True(OverviewManager.ShouldRefreshFocusedTask(now, default, default));
        Assert.False(OverviewManager.ShouldRefreshFocusedTask(now, now.AddMinutes(-1), default));
        Assert.False(OverviewManager.ShouldRefreshFocusedTask(now, default, now.AddMinutes(-1)));
        Assert.True(OverviewManager.ShouldRefreshFocusedTask(now, now.AddMinutes(-5), now.AddMinutes(-5)));
    }
}
