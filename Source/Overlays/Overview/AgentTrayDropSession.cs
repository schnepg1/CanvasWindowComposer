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
/// What <see cref="AgentTrayDropSession"/> needs from the overview while a drag is live:
/// whether a drop is allowed at all, what the in-flight selection move carries, whether
/// that source may still be docked, where a pointer projects and which tray it lands in,
/// and the mutation an accepted release performs. Implemented by <see cref="OverviewManager"/>,
/// so the session depends on one named contract instead of a dozen closures.
/// </summary>
internal interface ITrayDropHost
{
    /// <summary>False while a panel, editor or gesture owns the input.</summary>
    bool CanAcceptDrop { get; }

    /// <summary>The move the selection tool is applying, or null while nothing is dragged.</summary>
    CanvasSelectionMove? DragMove { get; }

    /// <summary>What <paramref name="move"/> carries, or null when it is no dockable note or skill folder.</summary>
    TrayDragPayload? SourceOf(CanvasSelectionMove move);

    /// <summary>Whether the source may still be docked in the current document and desktop.</summary>
    bool IsValidSource(TrayDragPayload source);

    /// <summary>The pass and pointer a canvas point projects to, or null off every monitor.</summary>
    (OverviewOverlay Pass, CanvasPointer Pointer)? ProjectDrag(CanvasPointer pointer);

    /// <summary>The tray drop zones of <paramref name="pass"/> in <paramref name="view"/>.</summary>
    AgentTrayDropZone[] ZonesOf(OverviewOverlay pass, CanvasViewTransform view);

    /// <summary>Classifies a pointer against <paramref name="zones"/>.</summary>
    AgentTrayDrop PickDrop(OverviewOverlay pass, CanvasPointer pointer, Rect movedNote,
        IReadOnlyList<AgentTrayDropZone> zones);

    /// <summary>Performs the docking mutation an accepted release asked for.</summary>
    void Commit(AgentCableKey tray, TrayDragPayload source);
}

/// <summary>
/// The preview/highlight state of a tray drag: which tray a dragged note or skill folder
/// would land in, the highlight published to the frame, the last tray click, and the
/// release that commits the drop. Extracted from <see cref="OverviewManager"/> so the drag
/// intent stops being shared partial state; it reads the drag and the tray it would land in
/// through <see cref="ITrayDropHost"/> and nothing else.
/// </summary>
internal sealed class AgentTrayDropSession
{
    private sealed record TrayDropIntent(OverviewOverlay Pass, AgentTrayDropZone Zone, TrayDragPayload Source,
        CanvasPointer Pointer, Rect MovedNote);

    private readonly ITrayDropHost _host;

    private TrayDropIntent? _intent;
    private AgentCableKey? _highlight;
    private (OverviewOverlay Pass, System.Drawing.Point Point)? _lastClick;

    internal AgentTrayDropSession(ITrayDropHost host) => _host = host;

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
        var move = _host.DragMove;
        if (move?.Pointer is not { } pointer || _host.SourceOf(move) is not { } source)
        {
            Clear();
            return;
        }
        if (!_host.CanAcceptDrop) return;
        if (_host.ProjectDrag(pointer) is not { } target)
        {
            Clear();
            return;
        }

        var zones = _host.ZonesOf(target.Pass, target.Pointer.View);
        if (RetainsInvalidIntent(target.Pass, TrayPointerDip(target.Pointer), source, zones)) return;
        Clear();
        if (!_host.IsValidSource(source)) return;
        var movedNote = MovedNoteDip(source, move, target.Pointer.View);
        var drop = _host.PickDrop(target.Pass, target.Pointer, movedNote, zones);
        if (drop.Zone is not { Active: true, NoteId: null } zone || !source.AcceptsZone(zone.Key.Kind)) return;
        _intent = new(target.Pass, zone, source, target.Pointer, movedNote);
        _highlight = zone.Key;
    }

    /// <summary>Commits the drop under the pointer, or reports why it is refused.</summary>
    internal AgentTrayDrop RouteRelease(CanvasSelectionMove move)
    {
        if (move.Pointer is not { } pointer || _host.SourceOf(move) is not { } source) return default;
        if (!_host.CanAcceptDrop || _host.ProjectDrag(pointer) is not { } target)
            return new(AgentTrayDropKind.Blocked);
        var zones = _host.ZonesOf(target.Pass, target.Pointer.View);
        if (RetainsInvalidIntent(target.Pass, TrayPointerDip(target.Pointer), source, zones))
            return new(AgentTrayDropKind.Blocked);
        var drop = _host.PickDrop(target.Pass, target.Pointer, MovedNoteDip(source, move, target.Pointer.View), zones);
        if (drop.Zone is { Active: true, NoteId: null } zone && _host.IsValidSource(source)
            && source.AcceptsZone(zone.Key.Kind))
        {
            _host.Commit(zone.Key, source);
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
        && last.Zone.IsWithinActivation(pointer) && (!_host.IsValidSource(source) || !zones.Contains(last.Zone)
            || _host.PickDrop(pass, last.Pointer, last.MovedNote, zones).Zone != last.Zone);

    private static Rect MovedNoteDip(TrayDragPayload source, CanvasSelectionMove move, CanvasViewTransform view)
    {
        var bounds = view.WorldToDip(source.Bounds with { X = source.Bounds.X + move.Dx, Y = source.Bounds.Y + move.Dy });
        return new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
}
