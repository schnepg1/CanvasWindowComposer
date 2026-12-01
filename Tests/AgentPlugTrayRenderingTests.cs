using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentPlugTrayRenderingTests
{
    [Theory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    public void PreviewAndEjectFollowTheTrimmedCableAnchorAtEitherDpi(double dpi) =>
        WorkspaceViewTests.OnSta(() =>
        {
            var context = Context(dpi);
            var note = AgentPlugDockingDocumentTests.Note(Guid.NewGuid()) with { Text = string.Join(" ", Enumerable.Repeat("Rules", 50)) };
            var card = new CanvasRect(-770, -145, 380, 190);
            var path = new AgentCablePath(new AgentCableCurve(new(-700, -100), new(-630, -100), new(-570, 170), new(-435, 170)));
            var pose = new AgentCablePose(new(Guid.NewGuid(), AgentPlugKind.Rules), card, path, 1, 1, 1, true, false, null);
            foreach (var sample in new[] { pose, pose with { Trim = 0.5 },
                new AgentCableRetraction(pose, 0, new(-650, -80)).Sample(120)! })
            {
                Assert.True(AgentPlugNodeLayout.TryProject(sample, context.View, new(context.Size), out var layout));
                Assert.Equal(AgentCableRenderer.VisibleEnd(sample, context.View), layout.Connection);
                Assert.Equal(new Rect(layout.Tray.Right - 24, layout.Tray.Top + 4, 20, 22), layout.Eject);
                var art = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, sample.Key.Kind, layout.Anchor, sample.Trim,
                    note, scale: layout.Scale, connection: layout.Connection));
                Assert.Contains(Descendants(art).OfType<GeometryDrawing>(), drawing =>
                    drawing.Geometry is EllipseGeometry { RadiusX: 4 } marker
                    && marker.Center == (Point)((layout.Connection - layout.Anchor) / layout.Scale));
                Assert.Contains(Descendants(art).OfType<DrawingGroup>(), group => group.Opacity == sample.Trim);
                Assert.Contains(Descendants(art).OfType<DrawingGroup>(), group => group.ClipGeometry?.Bounds.Size == layout.Excerpt.Size);
                Assert.Contains(Descendants(art).OfType<GeometryDrawing>(), drawing =>
                    drawing.Geometry.Bounds.Width == 3 && drawing.Brush is SolidColorBrush brush
                    && brush.Color == AgentCardLayout.PlugSockets[(int)sample.Key.Kind].Color);
                Assert.All(Descendants(art).OfType<GlyphRunDrawing>().Skip(1), run => Assert.False(run.GlyphRun.Characters.Count >= note.Text.Length));
            }
        });

    [Fact]
    public void HighlightFreezesWithReduceMotionAndBrainIgnoresTextAndHighlight() =>
        WorkspaceViewTests.OnSta(() =>
        {
            var context = Context(1);
            var anchor = new Point(100, 150);
            double Offset(long time, bool reduced)
            {
                var frame = context.Frame with { ReduceMotion = reduced };
                var art = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context with { Frame = frame, Timestamp = time },
                    AgentPlugKind.Role, anchor, 1, highlight: true));
                var ants = Assert.Single(Descendants(art).OfType<GeometryDrawing>(),
                    drawing => drawing.Pen?.DashStyle.Dashes.Count == 2);
                Assert.Equal(new[] { 4d, 3d }, ants.Pen.DashStyle.Dashes);
                Assert.Equal(new AgentPlugNodeLayout(anchor).Tray.Size, ants.Geometry.Bounds.Size);
                return ants.Pen.DashStyle.Offset;
            }
            Assert.NotEqual(Offset(20, false), Offset(35, false));
            Assert.Equal(Offset(20, true), Offset(35, true));
            var note = AgentPlugDockingDocumentTests.Note(Guid.NewGuid());
            var brain = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, AgentPlugKind.KnowledgeBrain, anchor, 1, note, highlight: true));
            Assert.DoesNotContain(Descendants(brain).OfType<DrawingGroup>(), group => group.ClipGeometry != null);
        });

    [Fact]
    public void SkillsNodeRendersCountAndHighlightCorrectly() =>
        WorkspaceViewTests.OnSta(() =>
        {
            var context = Context(1);
            var anchor = new Point(100, 150);

            var emptyArt = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, AgentPlugKind.Skills, anchor, 1));
            var emptyText = string.Concat(Descendants(emptyArt).OfType<GlyphRunDrawing>().SelectMany(d => d.GlyphRun.Characters));
            Assert.Contains("No skills", emptyText);

            var slot = new AgentPlugSlotState(AgentPlugKind.Skills, true, new(0, 0), SelectedSkillIds: ["s1", "s2"]);
            var activeArt = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, AgentPlugKind.Skills, anchor, 1, skillsSlot: slot));
            var activeText = string.Concat(Descendants(activeArt).OfType<GlyphRunDrawing>().SelectMany(d => d.GlyphRun.Characters));
            Assert.Contains("2 Skills active", activeText);
            Assert.Contains(Descendants(activeArt).OfType<GeometryDrawing>(), d =>
                d.Geometry.Bounds.Width == 3 && d.Brush is SolidColorBrush brush
                && brush.Color == AgentCardLayout.PlugSockets[(int)AgentPlugKind.Skills].Color);

            var highlightedArt = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, AgentPlugKind.Skills, anchor, 1, highlight: true));
            Assert.Contains(Descendants(highlightedArt).OfType<GeometryDrawing>(), d => d.Pen?.DashStyle.Dashes.Count == 2);
        });

    [Fact]
    public void SkillsNodeAndExpandedCardRenderOptOutBadges() =>
        WorkspaceViewTests.OnSta(() =>
        {
            var context = Context(1);
            var anchor = new Point(100, 150);

            var optOutSlot = new AgentPlugSlotState(
                AgentPlugKind.Skills,
                true,
                new(0, 0),
                SelectedSkillIds: ["s1"],
                IgnoreProjectSkills: true,
                IgnoreTeamSkills: true);

            var nodeArt = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, AgentPlugKind.Skills, anchor, 1, skillsSlot: optOutSlot));
            var nodeText = string.Concat(Descendants(nodeArt).OfType<GlyphRunDrawing>().SelectMany(d => d.GlyphRun.Characters));
            Assert.Contains("No Proj", nodeText);
            Assert.Contains("No Team", nodeText);

            var resolved = new ResolvedCardSkills(
                [new ResolvedSkillEntry(new SkillManifest("inherited-1", "Inherited", "Desc", [], null, "C:\\skills\\inherited-1", SkillOriginKind.Local), SkillProvenance.Team)],
                ["proj-1"],
                [],
                IgnoreProjectSkills: true,
                IgnoreTeamSkills: false);

            var resolvedArt = Draw(dc => AgentPlugNodeRenderer.Draw(dc, context, AgentPlugKind.Skills, anchor, 1, resolvedSkills: resolved));
            var resolvedText = string.Concat(Descendants(resolvedArt).OfType<GlyphRunDrawing>().SelectMany(d => d.GlyphRun.Characters));
            Assert.Contains("1 Skill active", resolvedText);
            Assert.Contains("No Proj", resolvedText);
            Assert.DoesNotContain("No Team", resolvedText);

            var card = new CanvasAnnotation(
                Guid.NewGuid(),
                Guid.NewGuid(),
                AnnotationKind.Text,
                new CanvasPoint(0, 0),
                new CanvasPoint(320, 190),
                "#38BDF8",
                Text: "Agent",
                AgentRole: "codex")
            {
                AgentPlugs = new AgentCardPlugsState(Expanded: true, Slots: [optOutSlot])
            };
            var missionCard = new MissionAgentCard(card);
            var layout = AgentCardLayout.FromDip(new CanvasRect(0, 0, 320, 190));
            var chrome = new AgentCardChromeRenderer(_ => null, _ => null, null, null, null, _ => resolved);
            var cardArt = Draw(dc => chrome.Draw(dc, context, missionCard, layout, HerdrSessions.FindAgent("codex"), Colors.Cyan));
            var cardText = string.Concat(Descendants(cardArt).OfType<GlyphRunDrawing>().SelectMany(d => d.GlyphRun.Characters));
            Assert.Contains("No Proj", cardText);
            Assert.Equal("Skills · 1 active [No Proj]", MissionCardLayer.FormatSkillsPlugSummary(resolved, null));
            Assert.Equal("Skills · 1 active [No Proj, No Team]", MissionCardLayer.FormatSkillsPlugSummary(null, optOutSlot));
        });

    private static OverviewAnnotationContext Context(double dpi) =>
        new(OverviewAnnotationSnapshot.Create([], 0, 0, 1, new(-900, -200, 900, 700), null, false),
            new(0, 0, 1, new(-900, -200, 900, 700), dpi, dpi), new(dpi, dpi), new(900 / dpi, 700 / dpi));

    private static DrawingGroup Draw(Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        return visual.Drawing;
    }

    private static IEnumerable<Drawing> Descendants(Drawing drawing) => drawing is DrawingGroup group
        ? new[] { drawing }.Concat(group.Children.SelectMany(Descendants)) : [drawing];
}
