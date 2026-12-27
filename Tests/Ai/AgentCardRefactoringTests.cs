using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public sealed class AgentCardRefactoringTests
{
    [Fact]
    public void VersionOneFilesOmitMissingPlugStateAndRecoverPopulatedPlugStateFromBackup()
    {
        var folder = Directory.CreateTempSubdirectory("canvas-agent-plugs-");
        try
        {
            var path = Path.Combine(folder.FullName, "annotations.json");
            var id = Guid.NewGuid();
            var desktop = Guid.NewGuid();
            File.WriteAllText(path, $$"""
                {"Version":1,"Items":[{"Id":"{{id}}","DesktopId":"{{desktop}}","Kind":3,
                "A":{"X":100,"Y":100},"B":{"X":380,"Y":240},"Text":"AI agent","AgentTaskId":"legacy","AgentRole":"codex"}]}
                """);

            var store = new AnnotationPersistence(path);
            var legacy = Assert.Single(store.Document.Items);
            Assert.Equal(id, legacy.Id);
            Assert.Null(legacy.AgentPlugs);
            Assert.True(store.Save());
            Assert.DoesNotContain("AgentPlugs", File.ReadAllText(path));

            var note = AgentPlugDockingDocumentTests.Note(desktop);
            var updated = legacy with
            {
                InInventory = true,
                AgentPlugs = new(true,
                [
                    new(AgentPlugKind.Context, true, new(140, -45), note.Id, new(-120, 30), 100000),
                    new(AgentPlugKind.KnowledgeBrain, false, new(20, 30), SelectedBrainId: "project")
                ])
            };
            store.Document.ApplyBatch(store.Document.Revision, desktop, [updated, note]);
            Assert.True(store.Save());
            Assert.Equal(new[] { updated, note }, new AnnotationPersistence(path).Document.Items);
            Assert.True(store.Save());

            var saved = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.Equal(1, saved["Version"]!.GetValue<int>());
            saved["Items"]![0]!["AgentPlugs"]!["Slots"]![0]!["ContextRadius"] = 100001;
            File.WriteAllText(path, saved.ToJsonString());

            var recovered = new AnnotationPersistence(path);
            Assert.Equal(new[] { updated, note }, recovered.Document.Items);
            Assert.Contains("Recovered", recovered.Status);
            Assert.Single(folder.GetFiles("*.corrupt-*"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void MalformedSlotsAndNonCardOwnersAreRejectedBeforeDocumentMutation()
    {
        var card = Card(Guid.NewGuid());
        var role = new AgentPlugSlotState(AgentPlugKind.Role, false, new(0, 0));
        var valid = card with { AgentPlugs = new(Slots: [role]) };
        AnnotationDocument.Validate([valid with { InInventory = true }]);
        var document = new AnnotationDocument([card]);
        CanvasAnnotation[] invalidOwners =
        [
            valid with { AgentRole = "" }, valid with { AgentTaskId = "" },
            valid with { Kind = AnnotationKind.Arrow }, valid with { InBackground = true }
        ];
        foreach (var invalid in invalidOwners)
            Assert.Throws<ArgumentException>(() => document.Put(invalid));

        ImmutableArray<AgentPlugSlotState>[] invalidSlots =
        [
            [role, role, role, role, role],
            [null!],
            [role, role with { Deployed = true }],
            [role with { Kind = (AgentPlugKind)500 }],
            [role with { RelativeOffset = new(double.NaN, 0) }],
            [role with { RelativeOffset = new(0, double.PositiveInfinity) }],
            [role with { ContextCenter = new(double.NegativeInfinity, 0) }],
            [role with { ContextRadius = 0 }],
            [role with { ContextRadius = -5 }],
            [role with { ContextRadius = double.NaN }],
            [role with { ContextRadius = double.PositiveInfinity }],
            [role with { ContextRadius = 100001 }]
        ];
        foreach (var slots in invalidSlots)
            Assert.Throws<ArgumentException>(() => document.Put(card with { AgentPlugs = new(Slots: slots) }));

        Assert.Equal(card, Assert.Single(document.Items));
        Assert.Equal(0, document.Revision);
        Assert.False(document.Undo(card.DesktopId));

        var ordered = new AnnotationDocument([card with { Id = Guid.NewGuid() }, valid]);
        Assert.Throws<ArgumentException>(() => ordered.SendToBack(card.DesktopId, card.Id));
        Assert.Equal(valid, ordered.Items.Last());
        Assert.Equal(0, ordered.Revision);
    }

    [Fact]
    public void PlugEqualityAndDefensiveCopiesPreserveRevisionAndHistory()
    {
        var role = new AgentPlugSlotState(AgentPlugKind.Role, false, new(1, 2));
        var note = AgentPlugDockingDocumentTests.Note(Guid.NewGuid());
        var rules = new AgentPlugSlotState(AgentPlugKind.Rules, true, new(-1, 2), note.Id);
        AgentPlugSlotState[] buffer = [role, rules];
        var state = new AgentCardPlugsState(true, ImmutableCollectionsMarshal.AsImmutableArray(buffer));
        var equivalent = new AgentCardPlugsState(true, [rules with { }, role with { }]);
        var before = Card(note.DesktopId) with { AgentPlugs = state };
        var document = new AnnotationDocument([before, note]);
        var after = before with { AgentPlugs = state with { Expanded = false } };
        document.Put(after);
        buffer[0] = role with { Deployed = true };

        Assert.True(document.Undo(before.DesktopId));
        Assert.Equal(equivalent, document.Items[0].AgentPlugs);
        Assert.Equal(state.GetHashCode(), equivalent.GetHashCode());
        var revision = document.Revision;
        var equivalentCard = before with { AgentPlugs = equivalent };
        document.Put(equivalentCard);
        Assert.False(document.Update(equivalentCard));
        Assert.False(document.ApplyBatch(revision, before.DesktopId, [equivalentCard]));
        Assert.Equal(revision, document.Revision);
        Assert.False(document.Undo(before.DesktopId));
        Assert.True(document.Undo(before.DesktopId, redo: true));
        Assert.Equal(after, document.Items[0]);
    }

    [Fact]
    public void NullDefaultAndEmptySlotArraysAreEquivalent()
    {
        var empty = new AgentCardPlugsState(Expanded: true);
        AgentCardPlugsState[] equivalent =
        [
            new(true, default(ImmutableArray<AgentPlugSlotState>)),
            new(true, ImmutableArray<AgentPlugSlotState>.Empty),
            JsonSerializer.Deserialize<AgentCardPlugsState>("""{"Expanded":true,"Slots":[]}""")!
        ];
        var card = Card(Guid.NewGuid()) with { AgentPlugs = empty };
        var document = new AnnotationDocument([card]);
        foreach (var state in equivalent)
        {
            Assert.Equal(empty, state);
            Assert.Equal(empty.GetHashCode(), state.GetHashCode());
            document.Put(card with { AgentPlugs = state });
        }
        Assert.Equal(0, document.Revision);
        Assert.False(document.Undo(card.DesktopId));
    }

    [Fact]
    public void AllVisibleLayoutElementsStayInsideTheCardAndHaveDisjointBounds()
    {
        double[] widths = [6, 159.99, 160, 161, 268, 276, 280, 450];
        double[] heights = [4, 49.99, 50, 74.99, 75, 104.99, 105, 134.99, 135, 179.99, 180, 181, 340];
        foreach (double width in widths)
        foreach (double height in heights)
        {
            var card = new Rect(-20, 30, width, height);
            var layout = new AgentCardLayout(card);
            bool hasControls = width >= 160 && height >= 50;
            Assert.Equal(hasControls, layout.HasCardControls);
            // Rows appear once the card box is tall enough for them at its own layout scale.
            Assert.Equal(hasControls && height >= 75 * layout.Scale, layout.TelemetryRect.HasValue);
            Assert.Equal(hasControls && height >= 105 * layout.Scale, layout.EnvironmentRect.HasValue);
            Assert.Equal(hasControls && height >= 135 * layout.Scale, layout.ConsoleToggleRect.HasValue);
            Assert.Equal(hasControls && height >= 180 * layout.Scale, layout.TerminalDrawerRect.HasValue);

            Rect?[] elements =
            [
                layout.AvatarRect, layout.TitleRect, layout.CloseRect, layout.PlayStopRect,
                layout.TelemetryRect, layout.EnvironmentRect, layout.ConsoleToggleRect, layout.TerminalDrawerRect
            ];
            var visible = elements.OfType<Rect>().ToArray();
            Assert.Equal(hasControls ? 4 + elements.Skip(4).Count(rect => rect.HasValue) : 0, visible.Length);
            for (int i = 0; i < visible.Length; i++)
            {
                Assert.True(card.Contains(visible[i]));
                for (int j = i + 1; j < visible.Length; j++)
                    Assert.False(visible[i].IntersectsWith(visible[j]), $"{width}×{height}: {visible[i]} overlaps {visible[j]}");
            }
        }
    }

    [Fact]
    public void QueryAndHitTestRespectDesktopIntroInventoryOrderAndProjectionCull()
    {
        var desktop = Guid.NewGuid();
        var bottom = Card(desktop);
        var top = bottom with { Id = Guid.NewGuid() };
        var tiny = top with { Id = Guid.NewGuid(), B = new(top.A.X + 5.99, top.A.Y + 4) };
        var document = new AnnotationDocument(
        [
            bottom, top, tiny, top with { Id = Guid.NewGuid(), InInventory = true },
            top with { Id = Guid.NewGuid(), InBackground = true }, Card(Guid.NewGuid()),
            top with { Id = Guid.NewGuid(), AgentRole = "" }
        ]);
        bool intro = false;
        var mode = OverviewMode.Zooming;
        var controller = Controller(document, desktop, mode: () => mode, intro: () => intro);
        Assert.Equal(new[] { bottom.Id, top.Id, tiny.Id }, controller.QueryCards().Select(c => c.Id));

        var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 1920, 1080));
        var pointer = Pointer(view, new(102, 102));
        Assert.Equal(top.Id, controller.HitCard(pointer)?.Id);
        document.Put(tiny with { B = new(tiny.A.X + 6, tiny.A.Y + 4) });
        Assert.Equal(tiny.Id, controller.HitCard(pointer)?.Id);
        document.Put(tiny with { B = new(tiny.A.X + 6, tiny.A.Y + 3.99) });
        Assert.Equal(top.Id, controller.HitCard(pointer)?.Id);

        intro = true;
        Assert.Empty(controller.QueryCards());
        Assert.Null(controller.HitCard(pointer));
        intro = false;
        mode = OverviewMode.Panning;
        Assert.Empty(controller.QueryCards());
        Assert.Null(controller.HitCard(pointer));
    }

    [Fact]
    public void AvatarCyclesCurrentSessionProfilesAndMenuOnlyChangesTheRole()
    {
        var card = Card(Guid.NewGuid()) with { Text = "AI agent" };
        var document = new AnnotationDocument([card]);
        IAgentSessionManager sessions = new MockAgentSessionManager();
        var controller = Controller(document, card.DesktopId, sessions: () => sessions);
        Assert.True(controller.CycleAgentProfile(card.Id));
        Assert.Equal(("claude", "Claude Code"), (document.Items[0].AgentRole, document.Items[0].Text));

        sessions = new MockAgentSessionManager
        {
            SupportedAgents = [HerdrSessions.FindAgent("claude"), HerdrSessions.FindAgent("opencode"), HerdrSessions.FindAgent("codex")]
        };
        Assert.True(controller.CycleAgentProfile(card.Id));
        Assert.Equal(("opencode", "OpenCode"), (document.Items[0].AgentRole, document.Items[0].Text));

        document.Put(document.Items[0] with { Text = "Build coordinator" });
        Assert.True(controller.CycleAgentProfile(card.Id));
        Assert.Equal(("codex", "Build coordinator"), (document.Items[0].AgentRole, document.Items[0].Text));

        document.Put(document.Items[0] with { Text = "AI agent" });
        var beforeMenu = document.Items[0];
        Assert.True(controller.SetAgentProfile(card.Id, "claude"));
        Assert.Equal(beforeMenu with { AgentRole = "claude", Text = "Claude Code" }, document.Items[0]);

        sessions = new MockAgentSessionManager();
        document.Put(document.Items[0] with { AgentName = "Planner" });
        Assert.True(controller.SetAgentProfile(card.Id, "strata-full"));
        Assert.Equal("Planner", document.Items[0].AgentName);
        Assert.Equal("Qwen4 · Jcode Full", document.Items[0].Text);
        Assert.False(controller.SetAgentProfile(card.Id, "unknown"));
    }

    [Fact]
    public void ResizeAndSpawnUseDesktopObstaclesAndCollapseClosesTheOverlayFirst()
    {
        var card = Card(Guid.NewGuid(), width: 140, height: 40) with { AgentWorkingFolder = @"C:\repo" };
        var document = new AnnotationDocument([card]);
        var obstacle = new CanvasRect(250, 100, 20, 40);
        var zone = new CanvasRect(50, 50, 600, 600);
        var lookups = new List<(Guid Desktop, Guid? Excluded)>();
        IReadOnlyList<CanvasRect> obstacles = [];
        var controller = Controller(document, card.DesktopId, obstacles: (desktop, excluded) =>
        {
            lookups.Add((desktop, excluded));
            return obstacles;
        }, zone: candidate =>
        {
            Assert.Equal(card.Id, candidate.Id);
            return zone;
        });

        var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 1920, 1080));
        var click = Pointer(view, new(140, 120));
        Action unused = () => throw new InvalidOperationException("A pill click expands without invoking a chrome control.");
        Assert.True(controller.TryHandleControlClick(click, new(card), unused, unused, unused, unused, unused));
        var expanded = document.Items[0];
        Assert.Equal(new CanvasRect(100, 100, 280, 140), expanded.Bounds);

        bool closed = false;
        void VerifyClosePrecededChange() => Assert.True(closed);
        document.Changed += VerifyClosePrecededChange;
        Assert.True(controller.CollapseAgentCard(card.Id, () =>
        {
            Assert.Equal(expanded, document.Items[0]);
            closed = true;
        }));
        document.Changed -= VerifyClosePrecededChange;
        Assert.True(closed);
        Assert.Equal(card.Bounds, document.Items[0].Bounds);

        obstacles = [obstacle];
        Assert.True(controller.ExpandAgentCard(card.Id));
        Assert.Equal(new CanvasRect(100, 156, 280, 140), document.Items[0].Bounds);
        var spawned = controller.SpawnSubagent(card.Id, "Scout");
        Assert.Equal((card.DesktopId, card.AgentTaskId, card.AgentRole, card.AgentWorkingFolder),
            (spawned.DesktopId, spawned.AgentTaskId, spawned.AgentRole, spawned.AgentWorkingFolder));
        Assert.Equal(new CanvasRect(100, 312, 280, 140), spawned.Bounds);
        Assert.Equal(3, lookups.Count);
        Assert.All(lookups, lookup => Assert.Equal((card.DesktopId, (Guid?)card.Id), lookup));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1.5, -1920)]
    public void LayerDrawsTheSameControlsThePointerCanHit(double dpi, int monitorX)
        => WorkspaceViewTests.OnSta(() =>
        {
            var view = new CanvasViewTransform(0, 0, 1, new(monitorX, 0, 1920, 1080), dpi, dpi);
            var desktop = Guid.NewGuid();
            var origin = view.LocalToWorld(new CanvasPoint(120, 120));
            var card = Card(desktop, height: 340).Translate(origin.X - 100, origin.Y - 100);
            var layout = AgentCardLayout.FromDip(view.WorldToDip(card.Bounds));
            var controller = Controller(new AnnotationDocument([card]), desktop);
            var rectangles = DrawLayer(view, [card]);

            Rect?[] clickable = [layout.AvatarRect, layout.PlayStopRect, layout.ConsoleToggleRect, layout.CloseRect, layout.EnvironmentRect];
            int actual = -1;
            bool Click(Rect rect) => controller.TryHandleControlClick(
                Pointer(view, new CanvasPoint(rect.X + rect.Width / 2, rect.Y + rect.Height / 2)), new(card),
                () => actual = 0, () => actual = 1, () => actual = 2, () => actual = 3, () => actual = 4);
            for (int i = 0; i < clickable.Length; i++)
            {
                var rect = Assert.IsType<Rect>(clickable[i]);
                Assert.Contains(rect, rectangles);
                Assert.True(Click(rect));
                Assert.Equal(i, actual);
            }
            Assert.False(Click(Assert.IsType<Rect>(layout.TitleRect)));
            Assert.False(Click(Assert.IsType<Rect>(layout.TelemetryRect)));
            Assert.False(Click(Assert.IsType<Rect>(layout.TerminalDrawerRect)));
        });

    [Fact]
    public void LayerRendersPillAndMiniPreviewAndSkipsCulledCards()
        => WorkspaceViewTests.OnSta(() =>
        {
            var view = new CanvasViewTransform(0, 0, 1, new(-1920, 0, 1920, 1080), 1.5, 1.5);
            var desktop = Guid.NewGuid();
            var pill = Card(desktop, width: 280, height: 60).Translate(-1920, 0);
            var mini = Card(desktop, width: 150, height: 80).Translate(-1920, 200);
            var tiny = Card(desktop, width: 8, height: 8).Translate(-1920, 400);
            var offscreen = Card(desktop).Translate(800, 0);
            var rectangles = DrawLayer(view, [pill, mini, tiny, offscreen]);
            var pillLayout = AgentCardLayout.FromDip(view.WorldToDip(pill.Bounds));
            var miniLayout = AgentCardLayout.FromDip(view.WorldToDip(mini.Bounds));

            Assert.Contains(pillLayout.Card, rectangles);
            Assert.Contains(miniLayout.Card, rectangles);
            Assert.Single(rectangles, rect => miniLayout.Card.Contains(rect));
            Assert.Single(rectangles, rect => pillLayout.Card.Contains(rect) && rect != pillLayout.Card);
            Assert.DoesNotContain(AgentCardLayout.FromDip(view.WorldToDip(tiny.Bounds)).Card, rectangles);
            Assert.DoesNotContain(AgentCardLayout.FromDip(view.WorldToDip(offscreen.Bounds)).Card, rectangles);
        });

    [Fact]
    public void HiddenEnvironmentAndToggleDoNotConsumeClicks()
    {
        var card = Card(Guid.NewGuid(), height: 104);
        var view = new CanvasViewTransform(0, 0, 1, new(0, 0, 1920, 1080));
        var controller = Controller(new AnnotationDocument([card]), card.DesktopId);
        Action unexpected = () => throw new InvalidOperationException("A hidden control cannot handle input.");
        var pointer = Pointer(view, new CanvasPoint(card.A.X + 30, card.A.Y + 83));
        Assert.False(controller.TryHandleControlClick(pointer, new(card), unexpected, unexpected, unexpected, unexpected, unexpected));
    }

    [Fact]
    public void NearbyZoomFramesReuseTelemetryArtworkAtTheirExactRowWidths()
        => WorkspaceViewTests.OnSta(() =>
        {
            var card = new MissionAgentCard(Card(Guid.NewGuid()));
            var layer = new MissionCardLayer(() => [card], _ => null, _ => null);
            var monitor = new CanvasRect(0, 0, 1920, 1080);
            var first = TelemetryDrawing(new CanvasViewTransform(0, 0, 0.75, monitor));
            var second = TelemetryDrawing(new CanvasViewTransform(0, 0, 0.752, monitor));
            Assert.NotEqual(first.Geometry.Bounds.Width, second.Geometry.Bounds.Width);
            Assert.Same(first.Brush, second.Brush);

            GeometryDrawing TelemetryDrawing(CanvasViewTransform view)
            {
                var layout = AgentCardLayout.FromDip(view.WorldToDip(card.Bounds));
                var rect = Assert.IsType<Rect>(layout.TelemetryRect);
                return Assert.Single(GeometryDrawings(RenderLayer(view, layer)),
                    drawing => drawing.Brush is VisualBrush && drawing.Geometry.Bounds == rect);
            }
        });

    [Fact]
    public void FullCardDrawsAStatusDotWhenTheTelemetryRowIsHidden()
        => WorkspaceViewTests.OnSta(() =>
        {
            var card = new MissionAgentCard(Card(Guid.NewGuid(), width: 300, height: 100));
            var layer = new MissionCardLayer(() => [card], _ => null, _ => null);
            var view = new CanvasViewTransform(0, 0, 0.6, new(0, 0, 1920, 1080));
            var layout = AgentCardLayout.FromDip(view.WorldToDip(card.Bounds));
            Assert.True(layout.HasCardControls);
            Assert.Null(layout.TelemetryRect);

            var dot = Assert.Single(GeometryDrawings(RenderLayer(view, layer))
                .Select(drawing => drawing.Geometry).OfType<EllipseGeometry>());
            Assert.Equal(new Point(layout.Card.Right - 10, layout.Card.Bottom - 10), dot.Center);
        });

    private static Rect[] DrawLayer(CanvasViewTransform view, CanvasAnnotation[] cards)
    {
        var layer = new MissionCardLayer(() => cards.Select(card => new MissionAgentCard(card)), _ => null, _ => null);
        return GeometryDrawings(RenderLayer(view, layer)).Select(drawing => drawing.Geometry)
            .OfType<RectangleGeometry>().Select(rectangle => rectangle.Rect).ToArray();
    }

    private static DrawingGroup RenderLayer(CanvasViewTransform view, MissionCardLayer layer)
    {
        var monitor = view.Monitor;
        var screen = new System.Drawing.Rectangle((int)monitor.X, (int)monitor.Y, (int)monitor.Width, (int)monitor.Height);
        var snapshot = OverviewAnnotationSnapshot.Create([], view.CameraX, view.CameraY, view.Zoom, screen, null, false);
        var context = new OverviewAnnotationContext(snapshot, view, new DpiScale(view.DpiX, view.DpiY),
            new Size(monitor.Width / view.DpiX, monitor.Height / view.DpiY));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            layer.Draw(dc, context);
        return visual.Drawing;
    }

    private static IEnumerable<GeometryDrawing> GeometryDrawings(Drawing drawing) => drawing switch
    {
        DrawingGroup group => group.Children.SelectMany(GeometryDrawings),
        GeometryDrawing geometry => [geometry],
        _ => []
    };

    private static CanvasAnnotation Card(Guid desktop, double width = 280, double height = 140) =>
        new(Guid.NewGuid(), desktop, AnnotationKind.Text, new(100, 100), new(100 + width, 100 + height),
            Text: "Codex", AgentTaskId: "phase-1", AgentRole: "codex");

    private static CanvasPointer Pointer(CanvasViewTransform view, CanvasPoint dip) =>
        new(0, view.DipToLocal(dip), CanvasPointerButton.Left, CanvasModifiers.None, view);

    private static AgentCardController Controller(AnnotationDocument document, Guid desktop,
        Func<OverviewMode>? mode = null, Func<bool>? intro = null,
        Func<Guid, Guid?, IReadOnlyList<CanvasRect>>? obstacles = null, Func<CanvasAnnotation, CanvasRect?>? zone = null,
        Func<IAgentSessionManager>? sessions = null)
    {
        var defaultSessions = new MockAgentSessionManager();
        return new(() => document, () => desktop, mode ?? (() => OverviewMode.Zooming), intro ?? (() => false),
            obstacles ?? ((_, _) => []), zone ?? (_ => null), sessions ?? (() => defaultSessions));
    }
}
