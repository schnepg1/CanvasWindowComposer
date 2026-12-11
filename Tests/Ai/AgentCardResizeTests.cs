using CanvasDesktop.CanvasView;
using CanvasDesktop.Overlays;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Focused checks for the manual agent-card resize: corner math, the handle hit geometry,
/// the one-step drag gesture and the context-menu toggle. The settings file is not touched.
/// </summary>
public class AgentCardResizeTests
{
    private static readonly CanvasRect Card = new(100, 100, 280, 140);

    [Theory]
    [InlineData(AgentCardResizeCorner.TopLeft, 40, 30, 140, 130, 240, 110)]
    [InlineData(AgentCardResizeCorner.TopRight, 40, 30, 100, 130, 320, 110)]
    [InlineData(AgentCardResizeCorner.BottomRight, 40, 30, 100, 100, 320, 170)]
    [InlineData(AgentCardResizeCorner.BottomLeft, 40, 30, 140, 100, 240, 170)]
    public void EveryCornerKeepsTheOppositeCornerFixed(AgentCardResizeCorner corner,
        double dx, double dy, double x, double y, double w, double h)
    {
        Assert.True(AgentCardResizeGeometry.TryResize(Card, corner, dx, dy, out var bounds));
        Assert.Equal(x, bounds.X, 6);
        Assert.Equal(y, bounds.Y, 6);
        Assert.Equal(w, bounds.Width, 6);
        Assert.Equal(h, bounds.Height, 6);
    }

    [Fact]
    public void DraggingPastTheOppositeCornerStopsAtTheMinimumCardBox()
    {
        Assert.True(AgentCardResizeGeometry.TryResize(Card, AgentCardResizeCorner.BottomRight,
            -100000, -100000, out var shrunk));
        Assert.Equal(AgentCardResizeGeometry.MinimumCardWidth, shrunk.Width, 6);
        Assert.Equal(AgentCardResizeGeometry.MinimumCardHeight, shrunk.Height, 6);
        // The top-left corner did not move.
        Assert.Equal(Card.X, shrunk.X, 6);
        Assert.Equal(Card.Y, shrunk.Y, 6);

        // A card that is already smaller than the minimum may still grow.
        var small = new CanvasRect(10, 10, 120, 40);
        Assert.True(AgentCardResizeGeometry.TryResize(small, AgentCardResizeCorner.TopLeft, -30, -10, out var grown));
        Assert.Equal(150, grown.Width, 6);
        Assert.Equal(50, grown.Height, 6);
    }

    [Fact]
    public void InvalidDragValuesAreRejected()
    {
        Assert.False(AgentCardResizeGeometry.TryResize(Card, AgentCardResizeCorner.TopLeft,
            double.NaN, 0, out var bounds));
        Assert.Equal(Card, bounds);
    }

    [Theory]
    [InlineData(AgentCardResizeCorner.TopLeft, CanvasCursor.ResizeNorthWestSouthEast)]
    [InlineData(AgentCardResizeCorner.BottomRight, CanvasCursor.ResizeNorthWestSouthEast)]
    [InlineData(AgentCardResizeCorner.TopRight, CanvasCursor.ResizeNorthEastSouthWest)]
    [InlineData(AgentCardResizeCorner.BottomLeft, CanvasCursor.ResizeNorthEastSouthWest)]
    public void CursorFollowsTheDraggedCorner(AgentCardResizeCorner corner, CanvasCursor expected)
    {
        Assert.Equal(expected, AgentCardResizeGeometry.CursorFor(corner));
    }

    [Fact]
    public void HandleHitTargetsSitOnTheProjectedCornersOnly()
    {
        var dip = new CanvasRect(100, 100, 280, 140);

        Assert.Equal(AgentCardResizeCorner.TopLeft, AgentCardResizeLayout.HitTest(dip, new CanvasPoint(100, 100)));
        Assert.Equal(AgentCardResizeCorner.TopRight, AgentCardResizeLayout.HitTest(dip, new CanvasPoint(380, 100)));
        Assert.Equal(AgentCardResizeCorner.BottomRight, AgentCardResizeLayout.HitTest(dip, new CanvasPoint(380, 240)));
        Assert.Equal(AgentCardResizeCorner.BottomLeft, AgentCardResizeLayout.HitTest(dip, new CanvasPoint(100, 240)));
        // The hit target reaches a little outside the corner, so the handle is easy to grab.
        Assert.Equal(AgentCardResizeCorner.TopLeft, AgentCardResizeLayout.HitTest(dip, new CanvasPoint(108, 108)));
        // The card body and the empty canvas stay free for the normal card hits.
        Assert.Null(AgentCardResizeLayout.HitTest(dip, new CanvasPoint(240, 170)));
        Assert.Null(AgentCardResizeLayout.HitTest(dip, new CanvasPoint(60, 60)));
    }

    [Fact]
    public void ThePlugGearBadgeNeverStartsAResize()
    {
        // The gear badge sits inside the card header, close to the top-left handle.
        var dip = new CanvasRect(100, 100, 280, 140);
        var gear = new AgentCardLayout(new System.Windows.Rect(100, 100, 280, 140)).PlugGearRect!.Value;

        Assert.Null(AgentCardResizeLayout.HitTest(dip,
            new CanvasPoint(gear.X + gear.Width / 2, gear.Y + gear.Height / 2)));
        Assert.Null(AgentCardResizeLayout.HitTest(dip, new CanvasPoint(gear.X + 1, gear.Y + 1)));
        // The corner itself still resizes.
        Assert.Equal(AgentCardResizeCorner.TopLeft, AgentCardResizeLayout.HitTest(dip, new CanvasPoint(100, 100)));
        // A card without controls has no gear, so its top-left corner resizes everywhere.
        var small = new CanvasRect(100, 100, 140, 100);
        Assert.Equal(AgentCardResizeCorner.TopLeft, AgentCardResizeLayout.HitTest(small, new CanvasPoint(100, 100)));
    }

    [Fact]
    public void HandleSizeFollowsTheProjectedCardBox()
    {
        // A normal card gets the full handle. A small projected card gets a small handle,
        // so the handle never covers a large part of the card.
        Assert.Equal(AgentCardResizeLayout.MaximumHandleSize,
            AgentCardResizeLayout.HandleSizeFor(new System.Windows.Rect(0, 0, 280, 140)), 6);
        double small = AgentCardResizeLayout.HandleSizeFor(new System.Windows.Rect(0, 0, 140, 70));
        Assert.True(small < AgentCardResizeLayout.MaximumHandleSize);
        Assert.Equal(AgentCardResizeLayout.MinimumHandleSize,
            AgentCardResizeLayout.HandleSizeFor(new System.Windows.Rect(0, 0, 48, 48)), 6);
    }

    [Fact]
    public void OnlyTheFocusedCardOffersResizeHandles()
    {
        var desktop = Guid.NewGuid();
        var card = AgentPlugStateTests.Card(desktop);
        var controller = AgentPlugStateTests.Controller(new AnnotationDocument([card]), desktop);
        var view = new CanvasViewTransform(0, 0, 1, new CanvasRect(0, 0, 1920, 1080));
        CanvasPointer At(double x, double y) => new(0, new CanvasPoint(x, y), CanvasPointerButton.Left,
            CanvasModifiers.None, view);

        Assert.NotNull(controller.HitResizeHandle(At(380, 240), card.Id));
        Assert.Null(controller.HitResizeHandle(At(380, 240), null));
        Assert.Null(controller.HitResizeHandle(At(380, 240), Guid.NewGuid()));
    }

    [Fact]
    public void AClickOnACardButtonNeverStartsAResize()
    {
        // The terminal toggle sits close to the bottom corners. Opening the terminal used to
        // start a corner drag and stretched the card, so buttons win over handles now.
        var dip = new CanvasRect(100, 100, 280, 140);
        var layout = new AgentCardLayout(new System.Windows.Rect(100, 100, 280, 140));

        var toggle = layout.ConsoleToggleRect!.Value;
        Assert.Null(AgentCardResizeLayout.HitTest(dip, new CanvasPoint(toggle.Right - 1, toggle.Bottom - 1)));
        Assert.Null(AgentCardResizeLayout.HitTest(dip, new CanvasPoint(toggle.Left + 1, toggle.Top + 1)));

        // The corner itself still resizes.
        Assert.Equal(AgentCardResizeCorner.BottomRight, AgentCardResizeLayout.HitTest(dip, new CanvasPoint(380, 240)));
    }

    [Fact]
    public void SmallProjectedCardsShowNoHandles()
    {
        // At a low zoom the handles would cover the card controls, so they stay hidden.
        var tiny = new CanvasRect(0, 0, AgentCardResizeLayout.MinimumShownCardSize - 1, 100);
        Assert.False(AgentCardResizeLayout.Shows(tiny));
        Assert.Null(AgentCardResizeLayout.HitTest(tiny, new CanvasPoint(0, 0)));
        Assert.True(AgentCardResizeLayout.Shows(new CanvasRect(0, 0, 280, 140)));
    }

    [Fact]
    public void OneDragPreviewsTheBoxOnceAndCommitsOneEdit()
    {
        var target = new AgentCardResizeTarget(Guid.NewGuid(), Card, AgentCardResizeCorner.BottomRight);
        var previews = new List<CanvasRect?>();
        CanvasRect? committed = null;
        var tool = new AgentCardResizeCanvasTool(_ => target, (_, bounds) => previews.Add(bounds),
            (_, bounds) => committed = bounds);

        Assert.True(tool.PointerDown(Pointer(380, 240)));
        Assert.True(tool.HasPendingInteraction);
        tool.PointerMove(Pointer(480, 340));
        Assert.Equal(new CanvasRect(100, 100, 380, 240), tool.Preview);
        tool.PointerUp(Pointer(480, 340));

        Assert.Equal(new CanvasRect(100, 100, 380, 240), committed);
        Assert.False(tool.HasPendingInteraction);
        Assert.Null(tool.Preview);
        // The live preview is cleared again after the commit.
        Assert.Equal(new CanvasRect(100, 100, 380, 240), previews[0]);
        Assert.Null(previews[^1]);
    }

    [Fact]
    public void AClickWithoutMovementCommitsNothing()
    {
        var target = new AgentCardResizeTarget(Guid.NewGuid(), Card, AgentCardResizeCorner.TopLeft);
        int commits = 0;
        var tool = new AgentCardResizeCanvasTool(_ => target, (_, _) => { }, (_, _) => commits++);

        Assert.True(tool.PointerDown(Pointer(100, 100)));
        tool.PointerUp(Pointer(100, 100));
        Assert.Equal(0, commits);
    }

    [Fact]
    public void CancelDropsThePreviewWithoutAnEdit()
    {
        var target = new AgentCardResizeTarget(Guid.NewGuid(), Card, AgentCardResizeCorner.BottomLeft);
        var previews = new List<CanvasRect?>();
        int commits = 0;
        var tool = new AgentCardResizeCanvasTool(_ => target, (_, bounds) => previews.Add(bounds), (_, _) => commits++);

        Assert.True(tool.PointerDown(Pointer(100, 240)));
        tool.PointerMove(Pointer(160, 260));
        tool.Cancel();
        Assert.False(tool.HasPendingInteraction);
        Assert.Null(previews[^1]);
        Assert.Equal(0, commits);
    }

    [Fact]
    public void TheResizeToolOnlyTakesAnUnmodifiedLeftPress()
    {
        var target = new AgentCardResizeTarget(Guid.NewGuid(), Card, AgentCardResizeCorner.BottomRight);
        var tool = new AgentCardResizeCanvasTool(_ => target, (_, _) => { }, (_, _) => { });

        Assert.False(tool.PointerDown(Pointer(380, 240) with { Button = CanvasPointerButton.Right }));
        Assert.False(tool.PointerDown(Pointer(380, 240) with { Modifiers = CanvasModifiers.Shift }));
        Assert.True(tool.PointerDown(Pointer(380, 240)));
        // A second press never steals a running drag.
        Assert.False(tool.PointerDown(Pointer(380, 240)));
    }

    [Fact]
    public void TerminalDrawerOnlyStaysOpenWhenTheCardIsTallEnough()
    {
        Assert.False(AgentCardController.KeepsTerminalDrawer(new CanvasRect(0, 0, 280, 140)));
        Assert.True(AgentCardController.KeepsTerminalDrawer(new CanvasRect(0, 0, 280, 340)));
        // A card that is twice as large needs twice the height for the same drawer.
        Assert.False(AgentCardController.KeepsTerminalDrawer(new CanvasRect(0, 0, 560, 280)));
        Assert.True(AgentCardController.KeepsTerminalDrawer(new CanvasRect(0, 0, 560, 360)));
    }

    [Fact]
    public void ContextMenuOffersACheckableResizeHandleToggle()
    {
        bool toggled = false;
        var note = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
            new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-resize", AgentRole: "codex");

        using var menu = AgentCardContextMenuBuilder.Build(note, isLive: false,
            _ => { }, () => { }, () => { }, () => { }, () => { }, () => { }, () => { },
            showResizeHandles: true, onToggleResizeHandles: () => toggled = true);

        var item = Assert.Single(menu.Items.OfType<ToolStripMenuItem>(),
            i => i.Text == "Resize handles");
        Assert.True(item.Checked);
        item.PerformClick();
        Assert.True(toggled);
    }

    private static CanvasPointer Pointer(double x, double y) => new(0, new CanvasPoint(x, y),
        CanvasPointerButton.Left, CanvasModifiers.None,
        new CanvasViewTransform(0, 0, 1, new CanvasRect(0, 0, 1920, 1080), 1, 1));
}
