using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

/// <summary>What a tray drag is carrying, resolved once per move.</summary>
internal sealed record TrayDragPayload(
    CanvasItemId Key,
    CanvasRect Bounds,
    CanvasAnnotation? Note = null,
    WorkspaceItem? FolderItem = null,
    string? SkillPathOrSlug = null)
{
    public bool IsSkillSource => FolderItem != null || SkillPathOrSlug != null;
    public bool AcceptsZone(AgentPlugKind kind) =>
        (Note != null && AgentPlugDocking.AcceptsText(kind))
        || (IsSkillSource && AgentPlugDocking.AcceptsSkills(kind));
}

/// <summary>
/// The drag in flight: the selection move being applied, the note or skill folder it
/// carries, and whether that source may still be docked in the current document.
/// </summary>
internal sealed class TrayDragSources
{
    private readonly Func<CanvasSelectionMove?> _move;
    private readonly Func<CanvasSelectionMove, TrayDragPayload?> _read;
    private readonly Func<TrayDragPayload, bool> _valid;

    internal TrayDragSources(Func<CanvasSelectionMove?> move,
        Func<CanvasSelectionMove, TrayDragPayload?> read,
        Func<TrayDragPayload, bool> valid)
    {
        _move = move;
        _read = read;
        _valid = valid;
    }

    /// <summary>The move the selection tool is applying, or null while nothing is dragged.</summary>
    internal CanvasSelectionMove? Current() => _move();

    /// <summary>What <paramref name="move"/> carries, or null when it is no dockable note or skill folder.</summary>
    internal TrayDragPayload? SourceOf(CanvasSelectionMove move) => _read(move);

    internal bool IsValid(TrayDragPayload source) => _valid(source);
}

/// <summary>
/// Where a drag would land: the pass and pointer a canvas point projects to, that pass's
/// trays, and the classification of a pointer against them.
/// </summary>
internal sealed class TrayDropTargets
{
    private readonly Func<CanvasPointer, (OverviewOverlay Pass, CanvasPointer Pointer)?> _project;
    private readonly Func<OverviewOverlay, CanvasViewTransform, AgentTrayDropZone[]> _zones;
    private readonly Func<OverviewOverlay, CanvasPointer, Rect, IReadOnlyList<AgentTrayDropZone>, AgentTrayDrop> _pick;

    internal TrayDropTargets(
        Func<CanvasPointer, (OverviewOverlay Pass, CanvasPointer Pointer)?> project,
        Func<OverviewOverlay, CanvasViewTransform, AgentTrayDropZone[]> zones,
        Func<OverviewOverlay, CanvasPointer, Rect, IReadOnlyList<AgentTrayDropZone>, AgentTrayDrop> pick)
    {
        _project = project;
        _zones = zones;
        _pick = pick;
    }

    internal (OverviewOverlay Pass, CanvasPointer Pointer)? Project(CanvasPointer pointer) => _project(pointer);

    internal AgentTrayDropZone[] Zones(OverviewOverlay pass, CanvasViewTransform view) => _zones(pass, view);

    internal AgentTrayDrop Pick(OverviewOverlay pass, CanvasPointer pointer, Rect movedNote,
        IReadOnlyList<AgentTrayDropZone> zones) => _pick(pass, pointer, movedNote, zones);
}

/// <summary>
/// The preview/highlight state of a tray drag: which tray a dragged note or skill folder
/// would land in, the highlight published to the frame, the last tray click, and the
/// release that commits the drop. Extracted from <see cref="OverviewManager"/> so the
/// drag intent stops being shared partial state; it reads the drag through
/// <see cref="TrayDragSources"/>, resolves the tray through <see cref="TrayDropTargets"/>
/// and hands the accepted drop back to the manager to commit.
/// </summary>
internal sealed class AgentTrayDropSession
{
    private sealed record TrayDropIntent(OverviewOverlay Pass, AgentTrayDropZone Zone, TrayDragPayload Source,
        CanvasPointer Pointer, Rect MovedNote);

    private readonly Func<bool> _canDrop;
    private readonly TrayDragSources _sources;
    private readonly TrayDropTargets _targets;
    private readonly Action<AgentCableKey, TrayDragPayload> _commit;

    private TrayDropIntent? _intent;
    private AgentCableKey? _highlight;
    private (OverviewOverlay Pass, System.Drawing.Point Point)? _lastClick;

    internal AgentTrayDropSession(Func<bool> canDrop, TrayDragSources sources, TrayDropTargets targets,
        Action<AgentCableKey, TrayDragPayload> commit)
    {
        _canDrop = canDrop;
        _sources = sources;
        _targets = targets;
        _commit = commit;
    }

    /// <summary>The tray highlighted on <paramref name="pass"/>, null on every other monitor.</summary>
    internal AgentCableKey? HighlightFor(OverviewOverlay pass) =>
        _intent?.Pass == pass ? _highlight : null;

    internal void Clear()
    {
        _intent = null;
        _highlight = null;
    }

    internal void ClearLastClick() => _lastClick = null;

    internal void RememberClick(OverviewOverlay pass, CanvasPoint position) =>
        _lastClick = (pass, new((int)position.X, (int)position.Y));

    /// <summary>Recomputes the tray the drag would land in and the highlight to draw.</summary>
    internal void UpdatePreview()
    {
        _highlight = null;
        var move = _sources.Current();
        if (move?.Pointer is not { } pointer || _sources.SourceOf(move) is not { } source)
        {
            Clear();
            return;
        }
        if (!_canDrop()) return;
        if (_targets.Project(pointer) is not { } target)
        {
            Clear();
            return;
        }

        var zones = _targets.Zones(target.Pass, target.Pointer.View);
        if (RetainsInvalidIntent(target.Pass, TrayPointerDip(target.Pointer), source, zones)) return;
        Clear();
        if (!_sources.IsValid(source)) return;
        var movedNote = MovedNoteDip(source, move, target.Pointer.View);
        var drop = _targets.Pick(target.Pass, target.Pointer, movedNote, zones);
        if (drop.Zone is not { Active: true, NoteId: null } zone || !source.AcceptsZone(zone.Key.Kind)) return;
        _intent = new(target.Pass, zone, source, target.Pointer, movedNote);
        _highlight = zone.Key;
    }

    /// <summary>Commits the drop under the pointer, or reports why it is refused.</summary>
    internal AgentTrayDrop RouteRelease(CanvasSelectionMove move)
    {
        if (move.Pointer is not { } pointer || _sources.SourceOf(move) is not { } source) return default;
        if (!_canDrop() || _targets.Project(pointer) is not { } target)
            return new(AgentTrayDropKind.Blocked);
        var zones = _targets.Zones(target.Pass, target.Pointer.View);
        if (RetainsInvalidIntent(target.Pass, TrayPointerDip(target.Pointer), source, zones))
            return new(AgentTrayDropKind.Blocked);
        var drop = _targets.Pick(target.Pass, target.Pointer, MovedNoteDip(source, move, target.Pointer.View), zones);
        if (drop.Zone is { Active: true, NoteId: null } zone && _sources.IsValid(source)
            && source.AcceptsZone(zone.Key.Kind))
        {
            _commit(zone.Key, source);
            return drop;
        }
        else if (drop.Zone is { } mismatch && !source.AcceptsZone(mismatch.Key.Kind))
        {
            return default;
        }
        return drop;
    }

    internal bool IsRepeatedClick(OverviewOverlay pass, System.Windows.Forms.MouseEventArgs e)
    {
        if (e.Button != System.Windows.Forms.MouseButtons.Left || e.Clicks < 2
            || _lastClick is not { } click || click.Pass != pass) return false;
        var tolerance = System.Windows.Forms.SystemInformation.DoubleClickSize;
        return Math.Abs(e.X - click.Point.X) <= tolerance.Width
            && Math.Abs(e.Y - click.Point.Y) <= tolerance.Height;
    }

    internal static Point TrayPointerDip(CanvasPointer pointer)
    {
        var point = pointer.View.LocalToDip(pointer.Position);
        return new(point.X, point.Y);
    }

    /// <summary>
    /// A preview that was refused stays on screen while the pointer is still within reach of
    /// its tray, so the row does not flicker between refused and absent states.
    /// </summary>
    private bool RetainsInvalidIntent(OverviewOverlay pass, Point pointer, TrayDragPayload source,
        IReadOnlyList<AgentTrayDropZone> zones) =>
        _intent is { } last && last.Pass == pass && last.Source == source
        && last.Zone.IsWithinActivation(pointer) && (!_sources.IsValid(source) || !zones.Contains(last.Zone)
            || _targets.Pick(pass, last.Pointer, last.MovedNote, zones).Zone != last.Zone);

    private static Rect MovedNoteDip(TrayDragPayload source, CanvasSelectionMove move, CanvasViewTransform view)
    {
        var bounds = view.WorldToDip(source.Bounds with { X = source.Bounds.X + move.Dx, Y = source.Bounds.Y + move.Dy });
        return new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
}
