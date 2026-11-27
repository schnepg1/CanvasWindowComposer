using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentCablePresentationTests
{
    private static readonly AgentCableKey Key = new(Guid.NewGuid(), AgentPlugKind.Role);
    private static readonly CanvasRect Bounds = new(100, 100, 280, 140);
    private static readonly CanvasPoint End = new(500, 200);

    [Fact]
    public void VisualBoundsTranslateBothAnchorsAndKeepTheStoredOffsetOnCommitOrCancel()
    {
        var track = new AgentCableTrack();
        var initial = track.Sample(Key, Bounds, End, 1, true, true, 0);
        var offset = new CanvasPoint(End.X - Bounds.X, End.Y - Bounds.Y);
        var moved = Bounds with { X = 192, Y = 175 };
        var end = new CanvasPoint(moved.X + offset.X, moved.Y + offset.Y);
        var dragged = track.Sample(Key, moved, end, 1, true, true, 32);
        Assert.Equal(AgentCardLayout.SocketWorldAnchor(moved, Key.Kind), dragged.Path.Curve.Start);
        Assert.Equal(end, dragged.Path.Curve.End);
        Assert.True(dragged.Animated);
        Assert.Same(dragged.Path, track.Sample(Key, moved, end, 1, true, true, 32).Path);
        var cancelled = track.Sample(Key, Bounds, End, 1, true, true, 48);
        Assert.Equal(initial.Path.Curve.Start, cancelled.Path.Curve.Start);
        Assert.Equal(initial.Path.Curve.End, cancelled.Path.Curve.End);
    }

    [Fact]
    public void StationaryPreviewAndDeploymentStopPulsingAfterSixHundredMilliseconds()
    {
        var track = new AgentCableTrack();
        var drawn = track.Sample(Key, Bounds, End, 1, false, true, 10);
        Assert.True(drawn.Animated);
        Assert.Equal(10, drawn.PulseStart);
        Assert.True(track.Sample(Key, Bounds, End, 1, false, true, 609).Animated);
        var still = track.Sample(Key, Bounds, End, 1, false, true, 610);
        Assert.Null(still.PulseStart);
        Assert.False(still.Animated);
        Assert.Same(drawn.Path, still.Path);
        Assert.True(track.Sample(Key, Bounds, End, 1, true, true, 900).Animated);
        Assert.False(track.Sample(Key, Bounds, End, 1, true, true, 1500).Animated);
    }

    [Fact]
    public void PersistedCablesAppearAtRestWhileANewDeploymentPulses()
    {
        var persisted = new AgentCableTrack().Sample(Key, Bounds, End, 1, true, true, 100);
        Assert.Null(persisted.PulseStart);
        Assert.False(persisted.Animated);
        var deployed = new AgentCableTrack().Sample(Key, Bounds, End, 1, true, true, 100, deploying: true);
        Assert.Equal(100, deployed.PulseStart);
        Assert.True(deployed.Animated);
        Assert.Equal(persisted.Path.Curve, deployed.Path.Curve);
    }

    [Fact]
    public void GearRetractionUsesSocketStaggerAndResumesFromCurrentProgress()
    {
        var gear = new AgentPlugAnimationState(true);
        gear.Retarget(false, 0, animate: true);
        var track = new AgentCableTrack();
        var ruleKey = Key with { Kind = AgentPlugKind.Rules };
        var sample = gear.Sample(90);
        var rules = track.Sample(ruleKey, Bounds, End, sample.Rules, true, true, 90, trimming: true);
        Assert.Equal(0.5, rules.Trim);
        Assert.Equal(1, sample.Role);
        Assert.True(rules.Animated);
        gear.Retarget(true, 90, animate: true);
        Assert.Equal(rules.Trim, gear.Sample(90).Rules);
    }

    [Fact]
    public void PillAndReturnEaseFromLastVisiblePoseAndEndAtTheirDeadlines()
    {
        var track = new AgentCableTrack();
        var pose = track.Sample(Key, Bounds, End, 0.8, true, true, 100);
        var pill = new CanvasPoint(194, 128);
        var closing = new AgentCableRetraction(pose, 100, pill);
        Assert.Same(pose.Path, closing.Sample(100)!.Path);
        var mid = closing.Sample(220)!;
        Assert.Equal(0.4, mid.Trim);
        Assert.Equal(0.5, mid.SocketCorrection);
        Assert.Equal(new((pose.Path.Curve.Start.X + pill.X) / 2, (pose.Path.Curve.Start.Y + pill.Y) / 2), mid.Path.Curve.Start);
        Assert.Equal(End, mid.Path.Curve.End);
        Assert.True(mid.ShowNode);
        Assert.NotNull(closing.Sample(339));
        Assert.Null(closing.Sample(340));

        var preview = track.Sample(Key, Bounds, End, 1, false, true, 100);
        var returned = new AgentCableRetraction(preview, 100);
        var halfway = returned.Sample(160)!;
        var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 700, 600), 1.5, 1.5);
        var card = AgentCardLayout.FromDip(view.WorldToDip(Bounds));
        var socket = AgentCardLayout.PlugSockets[(int)Key.Kind];
        Assert.Equal(card.SocketCenter(socket, 1), AgentCableRenderer.ProjectDistance(halfway, view, 0));
        Assert.Equal(preview.VisibleLength / 2, halfway.VisibleLength);
        Assert.Same(preview.Path, halfway.Path);
        Assert.False(returned.Sample(219)!.ShowNode);
        Assert.Null(returned.Sample(220));
    }

    [Fact]
    public void ReducedMotionSnapsToRestAndDisablesPulses()
    {
        var track = new AgentCableTrack();
        track.Sample(Key, Bounds, End, 1, true, true, 0);
        var moved = new CanvasPoint(920, 150);
        var pose = track.Sample(Key, Bounds, moved, 1, true, false, 24);
        var resting = new AgentCablePhysics();
        resting.Reset(AgentCardLayout.SocketWorldAnchor(Bounds, Key.Kind), moved, 24);
        Assert.Equal(resting.CurrentCurve, pose.Path.Curve);
        Assert.False(pose.Animated);
        Assert.Null(pose.PulseStart);
    }
}
