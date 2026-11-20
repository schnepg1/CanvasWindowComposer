using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentPlugInputTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    public void ChromeIsPickedInLocalDipsAcrossNegativeMonitorOrigins(double dpi)
    {
        var view = new CanvasViewTransform(0, 0, 1, new(-800, -200, 800, 600), dpi, dpi);
        var card = AgentPlugStateTests.Card(Guid.NewGuid(), -650, -80) with { AgentPlugs = new(true) };
        var controller = AgentPlugStateTests.Controller(new([card]), card.DesktopId);
        var layout = AgentCardLayout.FromDip(view.WorldToDip(card.Bounds));
        var badge = layout.PlugGearRect!.Value;
        CanvasPointer At(double x, double y) => new(0, view.DipToLocal(new(x, y)), CanvasPointerButton.Left, CanvasModifiers.None, view);

        var gear = At(badge.Left + 10, badge.Top + 6);
        Assert.Null(controller.HitCard(gear));
        Assert.Equal(new AgentPlugChromeHit(card.Id, null), controller.HitPlugChrome(gear, 0, Sample));
        foreach (var socket in AgentCardLayout.PlugSockets)
        {
            var center = layout.SocketCenter(socket, 1);
            Assert.Equal(new AgentPlugChromeHit(card.Id, socket.Kind), controller.HitPlugChrome(At(center.X, center.Y), 0, Sample));
            Assert.Null(controller.HitPlugChrome(At(center.X + 6, center.Y + 6), 0, Sample));
        }
        Assert.Null(controller.HitPlugChrome(At(-1, badge.Top), 0, Sample));
        var avatar = layout.AvatarRect!.Value;
        var body = At(avatar.Left + 5, avatar.Top + 5);
        Assert.Null(controller.HitPlugChrome(body, 0, Sample));
        Assert.Equal(card.Id, controller.HitCard(body)!.Id);
        bool cycled = false;
        Assert.True(controller.TryHandleControlClick(body, new(card), () => cycled = true,
            () => throw new InvalidOperationException(), () => throw new InvalidOperationException(),
            () => throw new InvalidOperationException(), () => throw new InvalidOperationException()));
        Assert.True(cycled);
    }

    [Fact]
    public void FrontmostBadgeSocketAndBodyTakePrecedenceInPaintOrder()
    {
        var desktop = Guid.NewGuid();
        var lower = AgentPlugStateTests.Card(desktop, x: 200, y: 170);
        var upper = AgentPlugStateTests.Card(desktop, x: 66, y: 170) with { AgentPlugs = new(true) };
        var doc = new AnnotationDocument([lower, upper]);
        var controller = AgentPlugStateTests.Controller(doc, desktop);
        var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 800, 600));
        var pointer = new CanvasPointer(0, new(206, 160), CanvasPointerButton.Left, CanvasModifiers.None, view);
        Assert.Equal(new AgentPlugChromeHit(upper.Id, AgentPlugKind.Role), controller.HitPlugChrome(pointer, 0, Sample));
        Assert.True(doc.Update(upper with { AgentPlugs = new(false) }));
        Assert.Equal(new AgentPlugChromeHit(lower.Id, null), controller.HitPlugChrome(pointer, 0, Sample));
        Assert.True(doc.Update(upper.Translate(0, -50)));
        Assert.Null(controller.HitPlugChrome(pointer, 0, Sample));
        Assert.True(doc.Update(upper with { A = lower.A, B = lower.B }));
        Assert.Equal(new AgentPlugChromeHit(upper.Id, null), controller.HitPlugChrome(pointer, 0, Sample));
    }

    [Theory]
    [InlineData(0, 0, 8, 22)]
    [InlineData(186, 0, 122, 22)]
    [InlineData(0, 106, 8, 68)]
    [InlineData(186, 106, 122, 68)]
    public void TooltipClampsAtEachViewportCorner(double x, double y, double expectedX, double expectedY)
    {
        var bounds = AgentPlugRenderer.TooltipBounds(new Rect(0, 0, 200, 120), new Rect(x, y, 14, 14), new Size(70, 30));
        Assert.Equal(new Rect(expectedX, expectedY, 70, 30), bounds);
        Assert.Null(AgentPlugRenderer.TooltipBounds(new Rect(0, 0, 10, 10), new Rect(1, 1, 2, 2), new Size(70, 30)));
    }

    [Fact]
    public void TooltipDrawsAboveCardsOnlyWhenItsChromeIsVisibleAndSettled()
        => WorkspaceViewTests.OnSta(() =>
        {
            var card = AgentPlugStateTests.Card(Guid.NewGuid()) with { AgentPlugs = new(true) };
            var track = new AgentPlugAnimationState();
            track.Retarget(true, 0, animate: true);
            var layer = new MissionCardLayer(() => [new(card)], _ => null, _ => null, samplePlugs: (_, t) => track.Sample(t));
            var frame = OverviewAnnotationSnapshot.Create([], 0, 0, 1, new(0, 0, 600, 500), null, false);
            int DrawingCount(long now, AgentPlugChromeHit? hit)
            {
                var visual = new DrawingVisual();
                var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 600, 500));
                using (var dc = visual.RenderOpen())
                    layer.Draw(dc, new(frame with { AgentPlugHover = hit }, view, new(1, 1), new(600, 500)) { Timestamp = now });
                return visual.Drawing.Children.Count;
            }
            var socket = new AgentPlugChromeHit(card.Id, AgentPlugKind.Role);
            Assert.Equal(DrawingCount(55, null), DrawingCount(55, socket));
            Assert.True(DrawingCount(375, socket) > DrawingCount(375, null));
            Assert.True(DrawingCount(0, new(card.Id, null)) > DrawingCount(0, null));
            Assert.Equal(DrawingCount(375, null), DrawingCount(375, new(Guid.NewGuid(), null)));
        });

    private static AgentPlugAnimationSample Sample(MissionAgentCard card, long _) =>
        AgentPlugAnimationSample.Settled(card.Layout.AgentPlugs?.Expanded == true);
}
