using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentCablePhysicsTests
{
    [Theory]
    [InlineData(160, 0, 48)]
    [InlineData(640, 0, 9.6)]
    [InlineData(0, 160, 0)]
    [InlineData(0, 0, 0)]
    public void RestCurveHasExactAnchorsAndExpectedSag(double dx, double dy, double sag)
    {
        var physics = new AgentCablePhysics();
        var start = new CanvasPoint(-100, 90);
        var end = new CanvasPoint(start.X + dx, start.Y + dy);
        physics.Reset(start, end, 100);
        Assert.True(physics.IsSettled);
        var curve = physics.CurrentCurve;
        Assert.Equal(start, curve.At(0));
        Assert.Equal(end, curve.At(1));
        Assert.Equal(start.X + dx / 2, curve.At(0.5).X, 9);
        Assert.Equal(start.Y + dy / 2 + sag, curve.At(0.5).Y, 9);
        var path = new AgentCablePath(curve);
        Assert.Equal(start, path.AtDistance(0));
        Assert.Equal(end, path.AtDistance(path.Length));
        if (start == end) Assert.Equal(0, path.Length);
    }

    [Fact]
    public void BothAnchorsMoveImmediatelyWhileBoundedMidpointEasesBackToRest()
    {
        var physics = new AgentCablePhysics();
        var rest = new AgentCablePhysics();
        physics.Reset(new(0, 0), new(200, 0), 0);
        var start = new CanvasPoint(1000, 30);
        var end = new CanvasPoint(1400, 160);
        rest.Reset(start, end, 0);
        physics.Advance(start, end, 0);
        Assert.Equal(start, physics.CurrentCurve.Start);
        Assert.Equal(end, physics.CurrentCurve.End);
        Assert.False(physics.IsSettled);
        var goal = rest.CurrentCurve.At(0.5);
        for (long now = 0; now <= 2000; now += 16)
        {
            physics.Advance(start, end, now);
            var midpoint = physics.CurrentCurve.At(0.5);
            Assert.InRange(double.Hypot(midpoint.X - goal.X, midpoint.Y - goal.Y), 0, 56.000000001);
        }
        Assert.True(physics.IsSettled);
        Assert.Equal(rest.CurrentCurve, physics.CurrentCurve);
        physics.Advance(start, start, 2100);
        Assert.True(physics.IsSettled);
        Assert.Equal(0, new AgentCablePath(physics.CurrentCurve).Length);
    }

    [Fact]
    public void LongFrameIsCappedAtEightStepsAndDuplicateStampDoesNotIntegrateAgain()
    {
        var a = new AgentCablePhysics();
        var b = new AgentCablePhysics();
        var start = new CanvasPoint(10, 20);
        var end = new CanvasPoint(210, 20);
        var moved = new CanvasPoint(250, 80);
        a.Reset(start, end, 0);
        b.Reset(start, end, 0);
        a.Advance(start, moved, 5000);
        b.Advance(start, moved, 67);
        Assert.Equal(b.CurrentCurve, a.CurrentCurve);
        a.Advance(start, moved, 5000);
        Assert.Equal(b.CurrentCurve, a.CurrentCurve);
        a.Advance(start, end, 5000);
        Assert.Equal(end, a.CurrentCurve.End);
    }

    [Fact]
    public void ArcLengthInterpolatesBetweenSamples()
    {
        var physics = new AgentCablePhysics();
        physics.Reset(new(25, 50), new(185, 50), 0);
        var path = new AgentCablePath(physics.CurrentCurve);
        Assert.True(path.Length > 160);
        var midpoint = path.AtDistance(path.Length / 2);
        Assert.Equal(physics.CurrentCurve.At(0.5).X, midpoint.X, 9);
        Assert.Equal(physics.CurrentCurve.At(0.5).Y, midpoint.Y, 9);
        var a = path.Point(4);
        var b = path.Point(5);
        var p = path.AtDistance((path.Distance(4) + path.Distance(5)) / 2);
        Assert.Equal((a.X + b.X) / 2, p.X, 9);
        Assert.Equal((a.Y + b.Y) / 2, p.Y, 9);
    }
}
