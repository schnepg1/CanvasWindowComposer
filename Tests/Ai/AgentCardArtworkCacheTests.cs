using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;
using CanvasDesktop.Overlays;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Focused checks for the retained card body. A card that only moves or resizes reuses its
/// artwork, and every visible change rebuilds it, so nothing stays stale after a drag.
/// </summary>
public class AgentCardArtworkCacheTests
{
    private static readonly Guid Desktop = Guid.NewGuid();

    [Fact]
    public void AnUnchangedCardReusesItsArtwork()
    {
        var card = Card();
        var layer = new MissionCardLayer(() => [new MissionAgentCard(card)], _ => null, _ => null);

        Draw(layer, card);
        var first = Assert.IsType<DrawingGroup>(layer.CachedArtwork(card.Id));

        Draw(layer, card);
        Assert.Same(first, layer.CachedArtwork(card.Id));
    }

    [Fact]
    public void AStatusChangeRebuildsTheArtwork()
    {
        AgentStatusReport? report = null;
        var card = Card();
        var layer = new MissionCardLayer(() => [new MissionAgentCard(card)], _ => report, _ => null);

        Draw(layer, card);
        var first = Assert.IsType<DrawingGroup>(layer.CachedArtwork(card.Id));

        report = new(card.AgentRole, AgentExecutionState.Working, "Building the cache");
        Draw(layer, card);
        Assert.NotSame(first, layer.CachedArtwork(card.Id));
    }

    [Fact]
    public void TheDragPreviewAndTheCommitBothReplaceTheArtworkBox()
    {
        CanvasAnnotation current = Card();
        var layer = new MissionCardLayer(() => [new MissionAgentCard(current)], _ => null, _ => null);

        Draw(layer, current);
        var original = Assert.IsType<DrawingGroup>(layer.CachedArtwork(current.Id));
        var widened = current with { B = new(current.B.X + 200, current.B.Y) };

        // The corner drag previews the new box without writing it to the document.
        Draw(layer, current, preview: widened.Bounds);
        AssertBox(widened.Bounds, layer.CachedArtworkBox(current.Id));
        var whileDragging = Assert.IsType<DrawingGroup>(layer.CachedArtwork(current.Id));
        Assert.NotSame(original, whileDragging);
        Assert.True(whileDragging.Bounds.Width > original.Bounds.Width);

        // The release writes the box. The next frame must follow the committed box, not the preview.
        current = widened;
        Draw(layer, current);
        AssertBox(widened.Bounds, layer.CachedArtworkBox(current.Id));

        // A later frame with the same box stays on the cache again.
        var afterCommit = layer.CachedArtwork(current.Id);
        Draw(layer, current);
        Assert.Same(afterCommit, layer.CachedArtwork(current.Id));
    }

    [Fact]
    public void APreviewThatEndsWithoutACommitFallsBackToTheCardBox()
    {
        var card = Card();
        var layer = new MissionCardLayer(() => [new MissionAgentCard(card)], _ => null, _ => null);
        Draw(layer, card);
        var original = layer.CachedArtwork(card.Id);

        Draw(layer, card, preview: card.Bounds with { Width = card.Bounds.Width + 120 });
        Assert.Equal(card.Bounds.Width + 120, layer.CachedArtworkBox(card.Id)!.Value.Width, 6);

        // Cancel: the next frame has no preview, so the card is drawn at its document box again.
        Draw(layer, card);
        AssertBox(card.Bounds, layer.CachedArtworkBox(card.Id));
        Assert.Equal(original!.Bounds, layer.CachedArtwork(card.Id)!.Bounds);
    }

    private static void AssertBox(CanvasRect expected, Rect? actual)
    {
        Assert.True(actual.HasValue, "The card has no retained body.");
        var box = actual!.Value;
        Assert.Equal(expected.X, box.X, 6);
        Assert.Equal(expected.Y, box.Y, 6);
        Assert.Equal(expected.Width, box.Width, 6);
        Assert.Equal(expected.Height, box.Height, 6);
    }

    private static void Draw(MissionCardLayer layer, CanvasAnnotation card, CanvasRect? preview = null)
    {
        const int width = 1400, height = 900;
        var view = new CanvasViewTransform(0, 0, 1, new CanvasRect(0, 0, width, height));
        var frame = OverviewAnnotationSnapshot.Create([], 0, 0, 1, new(0, 0, width, height), null, false,
            showHints: false);
        if (preview is { } box)
            frame = frame with
            {
                VisualAgentCardBounds = new Dictionary<Guid, CanvasRect> { [card.Id] = box }
            };
        var context = new OverviewAnnotationContext(frame, view, new DpiScale(1, 1), new Size(width, height));
        var visual = new DrawingVisual();
        using var dc = visual.RenderOpen();
        layer.Draw(dc, context);
    }

    private static CanvasAnnotation Card() => new(Guid.NewGuid(), Desktop, AnnotationKind.Text,
        new(100, 100), new(380, 240), Text: "Codex", AgentTaskId: "task-cache", AgentRole: "codex");
}
