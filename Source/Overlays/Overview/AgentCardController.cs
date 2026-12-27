using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed class AgentCardController(
    Func<AnnotationDocument?> getDocument,
    Func<Guid> getDesktop,
    Func<OverviewMode> getMode,
    Func<bool> isStartupIntroActive,
    Func<Guid, Guid?, IReadOnlyList<CanvasRect>> getObstacles,
    Func<CanvasAnnotation, CanvasRect?> getContainerZone,
    Func<IAgentSessionManager> getSessionManager)
{
    public IEnumerable<MissionAgentCard> QueryCards()
    {
        if (getMode() != OverviewMode.Zooming || isStartupIntroActive() || getDocument() is not { } document)
            return [];

        var desktop = getDesktop();
        return document.Items.Where(item => item.DesktopId == desktop && !item.InInventory && MissionAgentCard.IsCard(item))
            .Select(item => new MissionAgentCard(item));
    }

    public MissionAgentCard? HitCard(CanvasPointer pointer) =>
        QueryCards().LastOrDefault(card =>
            AgentCardLayout.IsVisible(pointer.View.WorldToDip(card.Bounds))
            && CanvasSelection.Contains(card.Bounds, pointer.World));

    public Guid? HitContextResend(CanvasPointer pointer, AgentRuntimePass frame)
    {
        var local = pointer.View.LocalToDip(pointer.Position);
        var point = new Point(local.X, local.Y);
        foreach (var (card, body) in frame.CardBodies)
        {
            if (!body.Contains(point)) continue;
            return frame.ResendRects.TryGetValue(card, out var rect) && rect.Contains(point) ? card : null;
        }
        return null;
    }

    /// <summary>The corner handle under the pointer on the focused full card, if any.</summary>
    public AgentCardResizeTarget? HitResizeHandle(CanvasPointer pointer, Guid? focused)
    {
        if (!AgentCardScale.ShowResizeHandles || focused is not { } focusedId) return null;

        var local = pointer.View.LocalToDip(pointer.Position);
        var dipPoint = new CanvasPoint(local.X, local.Y);
        foreach (var card in QueryCards().Reverse())
        {
            if (card.Id != focusedId) continue;
            if (AgentCardLayout.IsCompact(card.Bounds)) continue;
            var dip = pointer.View.WorldToDip(card.Bounds);
            if (!AgentCardLayout.IsVisible(dip)) continue;
            if (AgentCardResizeLayout.HitTest(dip, dipPoint) is not { } corner) continue;
            return new(card.Id, card.Bounds, corner);
        }
        return null;
    }

    /// <summary>Saves a manual card resize as one edit. The card keeps the terminal drawer open only when it still fits.</summary>
    public bool ApplyCardBounds(Guid cardId, CanvasRect bounds)
    {
        if (getDocument() is not { } document || FindCard(document, cardId) is not { } card) return false;
        if (!double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height)
            || bounds.Width < 1 || bounds.Height < 1 || bounds.Width > 100_000 || bounds.Height > 100_000) return false;
        if (card.Bounds == bounds) return false;
        return document.Update(WithBounds(card, bounds));
    }

    /// <summary>True when a card box still has room for the in-canvas terminal drawer.</summary>
    public static bool KeepsTerminalDrawer(CanvasRect bounds) =>
        bounds.Height >= 180 * AgentCardScale.ForBounds(bounds);

    public AgentPlugChromeHit? HitPlugChrome(CanvasPointer pointer, long now,
        Func<MissionAgentCard, long, AgentPlugAnimationSample> sample) => HitPlugTarget(pointer, now, sample).Chrome;

    public (AgentPlugChromeHit? Chrome, Guid? Body) HitPlugTarget(CanvasPointer pointer, long now,
        Func<MissionAgentCard, long, AgentPlugAnimationSample> sample,
        Func<MissionAgentCard, CanvasRect>? visualBounds = null)
    {
        var local = pointer.View.LocalToDip(pointer.Position);
        var point = new Point(local.X, local.Y);
        var viewport = pointer.View.LocalToDip(new CanvasRect(0, 0,
            pointer.View.Monitor.Width, pointer.View.Monitor.Height));
        if (point.X < 0 || point.Y < 0 || point.X >= viewport.Width || point.Y >= viewport.Height) return default;

        foreach (var (card, layout, samplePlugs) in ProjectPlugTargets(pointer.View, now, sample, visualBounds).Reverse())
        {
            foreach (var (socket, bounds) in PlugChromeAreas(card, layout, samplePlugs))
            {
                if (!bounds.Contains(point)) continue;
                double radius = AgentCardLayout.SocketRadius;
                var center = new Point(bounds.X + radius, bounds.Y + radius);
                if (socket == null || (point - center).LengthSquared <= radius * radius)
                    return (new(card.Id, socket), null);
            }
            if (layout.Card.Contains(point)) return (null, card.Id);
        }
        return default;
    }

    private IEnumerable<(MissionAgentCard Card, AgentCardLayout Layout, AgentPlugAnimationSample Sample)> ProjectPlugTargets(
        CanvasViewTransform view, long now, Func<MissionAgentCard, long, AgentPlugAnimationSample> sample,
        Func<MissionAgentCard, CanvasRect>? visualBounds)
    {
        foreach (var card in QueryCards())
        {
            var bounds = view.WorldToDip(visualBounds?.Invoke(card) ?? card.Bounds);
            if (!AgentCardLayout.IsVisible(bounds)) continue;
            var layout = AgentCardLayout.FromDip(bounds);
            var progress = !AgentCardLayout.IsCompact(card.Bounds) && layout.PlugGearRect.HasValue
                ? sample(card, now) : default;
            yield return (card, layout, progress);
        }
    }

    private static IEnumerable<(AgentPlugKind? Socket, Rect Bounds)> PlugChromeAreas(
        MissionAgentCard card, AgentCardLayout layout, AgentPlugAnimationSample sample)
    {
        if (AgentCardLayout.IsCompact(card.Bounds) || layout.PlugGearRect is not { } gear) yield break;
        yield return (null, gear);
        foreach (var socket in AgentCardLayout.PlugSockets)
        {
            double progress = sample.Socket(socket.Kind);
            if (progress > 0) yield return (socket.Kind, layout.SocketRect(socket, progress));
        }
    }

    internal IEnumerable<Geometry> PlugTargetOccluders(CanvasViewTransform view, Rect tray, long now,
        Func<MissionAgentCard, long, AgentPlugAnimationSample> sample, Func<MissionAgentCard, CanvasRect> visualBounds)
    {
        foreach (var (card, layout, samplePlugs) in ProjectPlugTargets(view, now, sample, visualBounds))
        {
            if (layout.Card.IntersectsWith(tray)) yield return new RectangleGeometry(layout.Card);
            foreach (var (socket, bounds) in PlugChromeAreas(card, layout, samplePlugs))
            {
                if (!bounds.IntersectsWith(tray)) continue;
                yield return socket == null ? new RectangleGeometry(bounds) : new EllipseGeometry(bounds);
            }
        }
    }

    public bool TryHandleControlClick(CanvasPointer pointer, MissionAgentCard card, Action onProfileCycle,
        Action onSessionToggle, Action onDrawerToggle, Action onDelete, Action onFolderChange)
    {
        var bounds = pointer.View.WorldToDip(card.Bounds);
        if (!AgentCardLayout.IsVisible(bounds)) return false;

        var layout = AgentCardLayout.FromDip(bounds);
        var localDip = pointer.View.LocalToDip(pointer.Position);
        var point = new Point(localDip.X, localDip.Y);
        if (!layout.Card.Contains(point)) return false;
        if (AgentCardLayout.IsCompact(card.Bounds)) return ExpandAgentCard(card.Id);

        Action? action = null;
        if (layout.AvatarRect?.Contains(point) == true) action = onProfileCycle;
        else if (layout.PlayStopRect?.Contains(point) == true) action = onSessionToggle;
        else if (layout.ConsoleToggleRect?.Contains(point) == true) action = onDrawerToggle;
        else if (layout.CloseRect?.Contains(point) == true) action = onDelete;
        else if (layout.EnvironmentRect?.Contains(point) == true) action = onFolderChange;

        if (action == null) return false;
        action();
        return true;
    }

    public bool CycleAgentProfile(Guid cardId)
    {
        if (getDocument() is not { } document || FindCard(document, cardId) is not { } current) return false;

        var sessions = getSessionManager();
        var profiles = sessions.SupportedAgents;
        if (profiles.Count == 0) return false;
        var previous = sessions.FindAgent(current.AgentRole);
        int index = 0;
        while (index < profiles.Count && !string.Equals(profiles[index].Id, previous.Id, StringComparison.OrdinalIgnoreCase))
            index++;

        var next = profiles[index + 1 < profiles.Count ? index + 1 : 0];
        return SetAgentProfile(cardId, next.Id);
    }

    public bool SetAgentProfile(Guid cardId, string roleId)
    {
        if (getDocument() is not { } document || FindCard(document, cardId) is not { } current) return false;
        var sessions = getSessionManager();
        var next = sessions.FindAgent(roleId);
        if (!string.Equals(next.Id, roleId, StringComparison.OrdinalIgnoreCase)) return false;
        string text = IsDefaultTitle(current.Text, sessions.FindAgent(current.AgentRole)) ? next.DisplayName : current.Text;
        return document.Update(current with { AgentRole = next.Id, Text = text });
    }

    public bool RenameAgentCard(Guid cardId, string name)
    {
        if (getDocument() is not { } document || FindCard(document, cardId) is not { } card) return false;

        name = name.Trim();
        if (name.Length > AnnotationDocument.MaximumAgentNameLength || name.Contains('\r') || name.Contains('\n'))
            return false;

        string? customName = name.Length == 0 ? null : name;
        return card.AgentName != customName && document.Update(card with { AgentName = customName });
    }

    public bool SetPlugsExpanded(Guid cardId, bool expanded)
    {
        if (getDocument() is not { } document
            || QueryCards().FirstOrDefault(card => card.Id == cardId) is not { } card
            || AgentCardLayout.IsCompact(card.Bounds)) return false;

        var current = card.Layout;
        if ((current.AgentPlugs?.Expanded == true) == expanded) return false;
        return document.Update(current with
        {
            AgentPlugs = (current.AgentPlugs ?? new()) with { Expanded = expanded }
        });
    }

    public AgentPlugDragSource? GetPlugDragSource(Guid cardId, AgentPlugKind kind)
    {
        var card = QueryCards().FirstOrDefault(card => card.Id == cardId);
        if (card?.Layout.AgentPlugs is not { Expanded: true } plugs || AgentCardLayout.IsCompact(card.Bounds))
            return null;
        var slot = (plugs.Slots ?? []).FirstOrDefault(slot => slot.Kind == kind);
        return new(card.Layout.DesktopId, cardId, kind, card.Bounds, slot);
    }

    public bool TrySetPlugDeployment(AgentPlugDragSource source, CanvasPoint? dropWorld)
    {
        if (!Enum.IsDefined(source.Kind) || GetPlugDragSource(source.CardId, source.Kind) != source
            || getDocument() is not { } document || FindCard(document, source.CardId) is not { AgentPlugs: { } plugs } card)
            return false;

        AgentPlugSlotState next;
        if (dropWorld is { } drop)
        {
            if (!IsValidPlugAnchor(drop)) return false;
            var offset = new CanvasPoint(drop.X - card.Bounds.X, drop.Y - card.Bounds.Y);
            if (!IsValidPlugAnchor(new(card.Bounds.X + offset.X, card.Bounds.Y + offset.Y))) return false;
            next = (source.Slot ?? new(source.Kind, false, default)) with { Deployed = true, RelativeOffset = offset };
        }
        else
        {
            if (source.Slot is not { Deployed: true } slot) return false;
            next = slot with { Deployed = false };
        }

        if (next == source.Slot) return false;
        ImmutableArray<AgentPlugSlotState> slots = plugs.Slots ?? [];
        slots = source.Slot is { } previous ? slots.Replace(previous, next) : slots.Add(next);
        return document.Update(card with { AgentPlugs = plugs with { Slots = slots } });
    }

    internal static bool IsValidPlugAnchor(CanvasPoint point) =>
        Math.Abs(point.X) <= 10_000_000 && Math.Abs(point.Y) <= 10_000_000;

    internal (CanvasAnnotation Owner, AgentPlugSlotState Slot)? ActiveTray(AgentCableKey key)
    {
        if (!AgentPlugDocking.AcceptsText(key.Kind) && !AgentPlugDocking.AcceptsSkills(key.Kind)) return null;
        var owner = QueryCards().FirstOrDefault(card => card.Id == key.CardId)?.Layout;
        if (owner?.AgentPlugs is not { Expanded: true, Slots: { } slots } || AgentCardLayout.IsCompact(owner.Bounds))
            return null;
        var slot = slots.FirstOrDefault(slot => slot.Kind == key.Kind);
        return slot is { Deployed: true } ? (owner, slot) : null;
    }

    internal bool TryCommitFrozenContext(AgentCableKey key, AgentPlugSlotState expectedSlot, AgentContextSnapshot snapshot)
    {
        if (key.Kind != AgentPlugKind.Context || getDocument() is not { } document
            || ActiveTray(key) is not { } target || target.Slot != expectedSlot
            || target.Owner.DesktopId != snapshot.DesktopId) return false;

        long revision = document.Revision;
        var plugs = target.Owner.AgentPlugs!;
        var updatedSlot = target.Slot with
        {
            ContextCenter = snapshot.Center.ToCanvasPoint(),
            ContextRadius = snapshot.Radius,
            FrozenContext = snapshot
        };
        var owner = target.Owner with { AgentPlugs = plugs with { Slots = plugs.Slots!.Value.Replace(target.Slot, updatedSlot) } };
        AnnotationDocument.Validate([owner]);
        AnnotationPersistence.SerializeWithinSizeLimit(document.Items.Select(item => item.Id == owner.Id ? owner : item));
        return document.ApplyBatch(revision, owner.DesktopId, [owner]);
    }

    public bool TryDockTextCard(AgentCableKey tray, CanvasAnnotation expectedTextCard)
    {
        if (!AgentPlugDocking.AcceptsText(tray.Kind)) return false;
        if (getDocument() is not { } document || ActiveTray(tray) is not { } target
            || target.Slot.DockedTextCardId != null || !AgentPlugDocking.IsEligible(expectedTextCard)
            || expectedTextCard.DesktopId != target.Owner.DesktopId || document.IsDocked(expectedTextCard.Id)
            || !document.Items.Contains(expectedTextCard)) return false;

        return document.Update(WithDockedNote(target.Owner, target.Slot, expectedTextCard.Id));
    }

    public bool TryEjectDockedTextCard(AgentCableKey tray, Guid expectedNoteId, CanvasPoint freeOrigin,
        Func<Guid, CanvasRect?>? resolveAnchor = null)
    {
        if (!AgentPlugDocking.AcceptsText(tray.Kind)) return false;
        if (getDocument() is not { } document || ActiveTray(tray) is not { } target
            || target.Slot.DockedTextCardId != expectedNoteId
            || document.Items.FirstOrDefault(item => item.Id == expectedNoteId) is not { } note) return false;

        var moved = note.Translate(freeOrigin.X - note.Bounds.X, freeOrigin.Y - note.Bounds.Y);
        if (!AnnotationDocument.ValidPoint(moved.A) || !AnnotationDocument.ValidPoint(moved.B)) moved = note;
        List<CanvasAnnotation> updates = [WithDockedNote(target.Owner, target.Slot, null), moved];
        CanvasRect? Bounds(Guid? id) => id == note.Id ? moved.Bounds
            : id is { } anchor ? resolveAnchor?.Invoke(anchor)
                ?? document.Items.FirstOrDefault(a => a.Id == anchor && a.DesktopId == note.DesktopId && !a.InInventory)?.Bounds : null;
        foreach (var arrow in document.Items.Where(item => item.DesktopId == note.DesktopId && item.Kind == AnnotationKind.Arrow
            && (item.SourceId == note.Id || item.TargetId == note.Id)))
        {
            var other = arrow.SourceId == note.Id ? arrow.TargetId : arrow.SourceId;
            if (other is { } id && id != note.Id && document.IsDocked(id)) continue;
            var source = Bounds(arrow.SourceId);
            var targetBounds = Bounds(arrow.TargetId);
            var (a, b) = AnnotationGeometry.ComputePortAnchors(
                source ?? new(arrow.A.X, arrow.A.Y, 0, 0), arrow.SourcePort,
                targetBounds ?? new(arrow.B.X, arrow.B.Y, 0, 0), arrow.TargetPort);
            if (source == null) a = arrow.A;
            if (targetBounds == null) b = arrow.B;
            if (AnnotationDocument.ValidPoint(a) && AnnotationDocument.ValidPoint(b)
                && AnnotationGeometry.Distance(a, b) >= 1) updates.Add(arrow with { A = a, B = b });
        }
        return document.ApplyBatch(document.Revision, note.DesktopId, updates);
    }

    private static CanvasAnnotation WithDockedNote(CanvasAnnotation owner, AgentPlugSlotState slot, Guid? noteId)
    {
        var plugs = owner.AgentPlugs!;
        return owner with { AgentPlugs = plugs with
        {
            Slots = plugs.Slots!.Value.Replace(slot, slot with { DockedTextCardId = noteId })
        }};
    }

    public bool TryUpdateSkillsSlot(Guid cardId, ImmutableArray<string> selectedSkillIds,
        bool ignoreProjectSkills, bool ignoreTeamSkills)
    {
        if (getDocument() is not { } document || FindCard(document, cardId) is not { } card) return false;

        ImmutableArray<string>? normalized = selectedSkillIds.IsDefaultOrEmpty
            ? null
            : selectedSkillIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        if (normalized is { IsDefaultOrEmpty: true }) normalized = null;

        var plugs = card.AgentPlugs ?? new();
        var slots = plugs.Slots ?? [];
        var existing = slots.FirstOrDefault(slot => slot.Kind == AgentPlugKind.Skills);
        var updated = (existing ?? new(AgentPlugKind.Skills, false, default)) with
        {
            SelectedSkillIds = normalized,
            IgnoreProjectSkills = ignoreProjectSkills,
            IgnoreTeamSkills = ignoreTeamSkills
        };

        if (Equals(existing, updated)) return false;
        slots = existing != null ? slots.Replace(existing, updated) : slots.Add(updated);
        return document.Update(card with { AgentPlugs = plugs with { Slots = slots } });
    }

    public bool TryAttachSkill(AgentCableKey tray, string skillId)
    {
        if (!AgentPlugDocking.AcceptsSkills(tray.Kind) || string.IsNullOrWhiteSpace(skillId)
            || getDocument() is not { } document || ActiveTray(tray) is not { } target)
            return false;

        var current = target.Slot.SelectedSkillIds is { IsDefaultOrEmpty: false } ids
            ? ids.ToList()
            : [];
        if (current.Contains(skillId, StringComparer.OrdinalIgnoreCase))
            return false;

        current.Add(skillId);
        return TryUpdateSkillsSlot(
            target.Owner.Id,
            [.. current],
            target.Slot.IgnoreProjectSkills,
            target.Slot.IgnoreTeamSkills);
    }

    public bool ExpandAgentCard(Guid cardId)
    {
        if (getDocument() is not { } document || FindCard(document, cardId) is not { } current) return false;

        var obstacles = getObstacles(current.DesktopId, cardId);
        var zone = getContainerZone(current);
        var inPlace = new CanvasRect(current.Bounds.X, current.Bounds.Y,
            AgentCardScale.CardWidth, AgentCardScale.CardHeight);
        var bounds = Fits(inPlace, obstacles, zone)
            ? inPlace
            : SubagentPlacementPlanner.PlanPlacement(current.Bounds, obstacles, zone, AgentCardScale.CardScale);

        document.Update(WithBounds(current, bounds));
        return true;
    }

    public bool CollapseAgentCard(Guid cardId, Action? closeTerminalOverlay = null)
    {
        if (getDocument() is not { } document || FindCard(document, cardId) is not { } current) return false;

        // Dispose and unregister the native overlay while its card still has the drawer bounds.
        closeTerminalOverlay?.Invoke();
        var bounds = new CanvasRect(current.Bounds.X, current.Bounds.Y,
            SubagentPlacementPlanner.CompactPillWidth, SubagentPlacementPlanner.CompactPillHeight);
        document.Update(WithBounds(current, bounds));
        return true;
    }

    public bool ToggleAgentCardSize(Guid cardId, Action? closeTerminalOverlay = null)
    {
        if (FindCard(getDocument(), cardId) is not { } current) return false;
        return AgentCardLayout.IsCompact(current.Bounds) ? ExpandAgentCard(cardId) : CollapseAgentCard(cardId, closeTerminalOverlay);
    }

    /// <summary>
    /// Resizes an expanded card to the configured card scale at its own position. A compact
    /// satellite pill and a collapsed card keep their size, and an open console drawer stays open.
    /// </summary>
    public bool ResizeAgentCardToScale(Guid cardId)
    {
        if (getDocument() is not { } document || FindCard(document, cardId) is not { } current) return false;
        if (AgentCardLayout.IsCompact(current.Bounds)) return false;

        double width = AgentCardScale.CardWidth;
        double height = current.Bounds.Height >= 180 ? AgentCardScale.TerminalOpenCardHeight : AgentCardScale.CardHeight;
        if (Math.Abs(current.Bounds.Width - width) < 0.5 && Math.Abs(current.Bounds.Height - height) < 0.5) return false;

        return document.Update(WithBounds(current, new CanvasRect(current.Bounds.X, current.Bounds.Y, width, height)));
    }

    public CanvasAnnotation SpawnSubagent(Guid parentCardId, string name, string? profileId = null, string? worktreeFolder = null)
    {
        var document = getDocument() ?? throw new InvalidOperationException("Annotation document is not available.");
        var parent = FindCard(document, parentCardId)
            ?? throw new ArgumentException($"Parent agent card with ID {parentCardId} not found.", nameof(parentCardId));
        var obstacles = getObstacles(parent.DesktopId, parentCardId);
        var placement = SubagentPlacementPlanner.PlanPlacement(
            parent.Bounds, obstacles, getContainerZone(parent), AgentCardScale.CardScale);
        var subagent = new CanvasAnnotation(Guid.NewGuid(), parent.DesktopId, AnnotationKind.Text,
            new CanvasPoint(placement.X, placement.Y), new CanvasPoint(placement.Right, placement.Bottom),
            Text: name, AgentTaskId: parent.AgentTaskId, AgentRole: profileId ?? parent.AgentRole)
        {
            AgentWorkingFolder = worktreeFolder ?? parent.AgentWorkingFolder
        };

        document.Put(subagent);
        return subagent;
    }

    private static CanvasAnnotation? FindCard(AnnotationDocument? document, Guid cardId) =>
        document?.Items.FirstOrDefault(item => item.Id == cardId && MissionAgentCard.IsCard(item));

    private static bool IsDefaultTitle(string text, AgentProfile profile) =>
        string.IsNullOrWhiteSpace(text) || text == "AI agent"
        || string.Equals(text, profile.DisplayName, StringComparison.OrdinalIgnoreCase);

    private static CanvasAnnotation WithBounds(CanvasAnnotation card, CanvasRect bounds) =>
        card with { A = new(bounds.X, bounds.Y), B = new(bounds.Right, bounds.Bottom) };

    private static bool Fits(CanvasRect slot, IReadOnlyList<CanvasRect> obstacles, CanvasRect? container)
    {
        if (container is { } zone && (slot.X < zone.X || slot.Right > zone.Right || slot.Y < zone.Y || slot.Bottom > zone.Bottom))
            return false;

        return !obstacles.Any(slot.IntersectsWith);
    }
}
