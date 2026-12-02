using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentPlugAnimationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SocketsStaggerInTheirTargetOrderAndSettleAt375Milliseconds(bool expanded)
    {
        const long start = 500;
        var state = new AgentPlugAnimationState(!expanded);
        var initial = AgentPlugAnimationSample.Settled(!expanded);
        var final = AgentPlugAnimationSample.Settled(expanded);
        state.Retarget(expanded, start, animate: true);
        Assert.Equal(initial.Gear, state.Sample(start).Gear);
        Assert.Equal(.5, state.Sample(start + 90).Gear);
        Assert.Equal(final.Gear, state.Sample(start + 180).Gear);
        var order = AgentCardLayout.PlugSockets.Where(s => s.Kind != AgentPlugKind.Skills).Select(socket => socket.Kind).ToArray();
        if (!expanded) Array.Reverse(order);
        for (int i = 0; i < order.Length; i++)
        {
            long delay = 65 * i;
            var kind = order[i];
            Assert.Equal(initial.Socket(kind), state.Sample(start + delay).Socket(kind));
            Assert.NotEqual(initial.Socket(kind), state.Sample(start + delay + 1).Socket(kind));
            Assert.Equal(final.Socket(kind), state.Sample(start + delay + 180).Socket(kind));
            for (long t = start; t <= start + 375; t++)
                Assert.InRange(state.Sample(t).Socket(kind), 0, expanded ? 1.12 : 1);
        }
        for (long t = start; t <= start + 375; t++)
            Assert.InRange(state.Sample(t).Socket(AgentPlugKind.Skills), 0, expanded ? 1.12 : 1);
        if (expanded) Assert.True(state.Sample(start + 100).Role > 1);
        Assert.True(state.IsAnimating(start + 374));
        Assert.False(state.IsAnimating(start + 375));
        Assert.Equal(final, state.Sample(start + 375));
    }

    [Fact]
    public void RetargetingKeepsCurrentValuesAndCompactsUnusedStaggers()
    {
        var state = new AgentPlugAnimationState();
        state.Retarget(true, 0, animate: true);
        var partial = state.Sample(40);
        state.Retarget(false, 40, animate: true);
        Assert.Equal(partial, state.Sample(40));
        Assert.True(state.Sample(41).Role < partial.Role);
        Assert.Equal(0, state.Sample(41).Context);
        Assert.False(state.IsAnimating(220));
        state.Retarget(true, 220, animate: true);
        var opening = state.Sample(370);
        state.Retarget(false, 370, animate: true);
        Assert.Equal(opening, state.Sample(370));
        Assert.True(state.Sample(371).KnowledgeBrain < opening.KnowledgeBrain);
        Assert.Equal(opening.Context, state.Sample(435).Context);
        Assert.True(state.Sample(436).Context < opening.Context);
        state.Retarget(true, 436, animate: true);
        Assert.True(state.IsAnimating(436));
        Assert.Equal(AgentPlugAnimationSample.Settled(true), state.Sample(811));
    }

    [Fact]
    public void SnapCancelsAnExistingTransitionEvenWhenTargetMatches()
    {
        var state = new AgentPlugAnimationState();
        state.Retarget(true, 100, animate: true);
        state.Retarget(true, 160, animate: false);
        Assert.Equal(AgentPlugAnimationSample.Settled(true), state.Sample(160));
        state.Retarget(false, 170, animate: false);
        Assert.Equal(AgentPlugAnimationSample.Settled(false), state.Sample(170));
    }

    [Fact]
    public void SurfaceStartsWhenDemandArrivesAndInvalidatesTheLastFrameBeforeIdling()
        => WorkspaceViewTests.OnSta(() =>
        {
            var track = new AgentPlugAnimationState();
            long now = 0;
            var surface = new OverviewAnnotationSurface();
            var layers = new MissionCardLayer(() => [], _ => null, _ => null, hasAnimatedPlugs: () => track.IsAnimating(now));
            surface.SetDrawingLayers([layers]);
            var timer = (DispatcherTimer)typeof(OverviewAnnotationSurface)
                .GetField("_glowTimer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(surface)!;
            var frame = OverviewAnnotationSnapshot.Create([], 0, 0, 1, new(0, 0, 800, 500), null, false, showHints: false);
            void Layout()
            {
                surface.Measure(new Size(800, 500));
                surface.Arrange(new Rect(0, 0, 800, 500));
                Assert.True(surface.IsArrangeValid);
            }
            surface.Update(frame);
            Layout();
            Assert.False(timer.IsEnabled);
            track.Retarget(true, now, animate: true);
            surface.Update(frame);
            Assert.True(timer.IsEnabled);
            Assert.False(surface.IsArrangeValid);
            Layout();

            now = 375;
            var dispatcherFrame = new DispatcherFrame();
            bool invalidated = false;
            timer.Tick += (_, _) =>
            {
                invalidated = !surface.IsArrangeValid;
                dispatcherFrame.Continue = false;
            };
            var deadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            deadline.Tick += (_, _) => dispatcherFrame.Continue = false;
            deadline.Start();
            try { Dispatcher.PushFrame(dispatcherFrame); }
            finally { deadline.Stop(); surface.ClearAnimation(); }
            Assert.True(invalidated);
            surface.Update(frame);
            Assert.False(timer.IsEnabled);
        });

    [Fact]
    public void FrameTimestampSamplesTheSameTransitionAcrossMonitorPassesAndMotionSnaps()
        => WorkspaceViewTests.OnSta(() =>
        {
            var card = AgentPlugStateTests.Card(Guid.NewGuid(), x: 100, width: 400) with { AgentPlugs = new(true) };
            var track = new AgentPlugAnimationState();
            track.Retarget(true, 20, animate: true);
            var samples = new List<AgentPlugAnimationSample>();
            var layer = new MissionCardLayer(() => [new(card)], _ => null, _ => null,
                samplePlugs: (_, now) =>
                {
                    var sample = track.Sample(now);
                    samples.Add(sample);
                    return sample;
                });
            var visual = new DrawingVisual();
            foreach (int offset in new[] { 0, 120 })
            {
                var frame = OverviewAnnotationSnapshot.Create([], 0, 0, 1, new(offset, 0, 600, 500), null, false);
                var view = new CanvasViewTransform(0, 0, 1, new(offset, 0, 600, 500));
                var context = new OverviewAnnotationContext(frame, view, new(1, 1), new(600, 500)) { Timestamp = 150 };
                using var dc = visual.RenderOpen();
                layer.Draw(dc, context);
                layer.Draw(dc, context with { Frame = frame with { MotionActive = true } });
                layer.Draw(dc, context with { Frame = frame with { ReduceMotion = true } });
            }
            Assert.Equal(new[] { track.Sample(150), track.Sample(150) }, samples);
        });
}
