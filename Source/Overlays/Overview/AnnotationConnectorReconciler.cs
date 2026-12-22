using System;
using System.Collections.Generic;
using System.Linq;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

// Owns connector reentrancy only; document, selection and persistence remain with the caller.
internal sealed class AnnotationConnectorReconciler(
    AnnotationDocument document, Func<Guid> desktop,
    Func<IReadOnlyList<CanvasSelectionItem>> selectionItems, Action save)
{
    private readonly AnnotationDocument _document = document;
    private readonly Func<Guid> _desktop = desktop;
    private readonly Func<IReadOnlyList<CanvasSelectionItem>> _selectionItems = selectionItems;
    private readonly Action _save = save;
    private bool _reconcilingArrows;

    internal void CleanOrphanedArrows(bool workspaceAvailable)
    {
        // Without the workspace there are no card items to check against, so every card
        // connector would look orphaned. Waiting for the workspace is always the safe answer.
        if (!workspaceAvailable) return;
        var validIds = _selectionItems().Select(i => i.Key.Id).ToHashSet();
        validIds.UnionWith(_document.Items.Where(a => a.DesktopId == _desktop()
            && _document.IsDocked(a.Id)).Select(a => a.Id));
        var currentDesktop = _desktop();
        var arrows = _document.Items
            .Where(a => a.DesktopId == currentDesktop && a.Kind == AnnotationKind.Arrow)
            .ToList();
        if (arrows.Count == 0) return;

        var detached = new List<CanvasAnnotation>();
        var orphaned = new List<Guid>();
        foreach (var arrow in arrows)
        {
            bool sourceInvalid = arrow.SourceId.HasValue && !validIds.Contains(arrow.SourceId.Value);
            bool targetInvalid = arrow.TargetId.HasValue && !validIds.Contains(arrow.TargetId.Value);
            if (!sourceInvalid && !targetInvalid) continue;
            // A live window has no durable identity after a restart. Keep the user's arrow
            // and its shape instead of deleting the connector along with the window.
            var kept = arrow;
            if (sourceInvalid && arrow.SourceEphemeral) { kept = kept with { SourceId = null, SourcePort = ConnectionPort.Auto, SourceEphemeral = false }; sourceInvalid = false; }
            if (targetInvalid && arrow.TargetEphemeral) { kept = kept with { TargetId = null, TargetPort = ConnectionPort.Auto, TargetEphemeral = false }; targetInvalid = false; }
            if (sourceInvalid || targetInvalid) orphaned.Add(arrow.Id);
            else detached.Add(kept);
        }
        if (detached.Count == 0 && orphaned.Count == 0) return;
        // Losing a window is not an edit: the detach follows from it and must not leave
        // phantom entries on the undo stack that the user never made.
        if (detached.Count > 0)
        {
            _reconcilingArrows = true;
            try { _document.ApplyDerivedChange(currentDesktop, detached); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            finally { _reconcilingArrows = false; }
        }
        // A connector to a deleted note or card is gone for good, so that stays undoable.
        foreach (var id in orphaned) _document.Delete(currentDesktop, id);
        _save();
    }

    internal void ReconcileConnectedArrows()
    {
        if (_reconcilingArrows) return;
        var currentDesktop = _desktop();
        var connectedArrows = _document.Items
            .Where(a => a.DesktopId == currentDesktop && a.Kind == AnnotationKind.Arrow && !_document.IsHiddenByPlugDocking(a) && (a.SourceId.HasValue || a.TargetId.HasValue))
            .ToList();
        if (connectedArrows.Count == 0) return;

        var boundsById = new Dictionary<Guid, CanvasRect>();
        foreach (var item in _selectionItems())
        {
            boundsById[item.Key.Id] = item.Bounds;
        }

        var updated = new List<CanvasAnnotation>();
        foreach (var arrow in connectedArrows)
        {
            CanvasRect srcBounds = default;
            bool hasSrc = arrow.SourceId.HasValue && boundsById.TryGetValue(arrow.SourceId.Value, out srcBounds);
            CanvasRect tgtBounds = default;
            bool hasTgt = arrow.TargetId.HasValue && boundsById.TryGetValue(arrow.TargetId.Value, out tgtBounds);
            if (!hasSrc && !hasTgt) continue;

            CanvasPoint newA, newB;
            if (hasSrc && hasTgt)
            {
                (newA, newB) = AnnotationGeometry.ComputePortAnchors(srcBounds, arrow.SourcePort, tgtBounds, arrow.TargetPort);
            }
            else if (hasSrc)
            {
                (newA, _) = AnnotationGeometry.ComputePortAnchors(srcBounds, arrow.SourcePort, new CanvasRect(arrow.B.X, arrow.B.Y, 0, 0), ConnectionPort.Auto);
                newB = arrow.B;
            }
            else
            {
                (_, newB) = AnnotationGeometry.ComputePortAnchors(new CanvasRect(arrow.A.X, arrow.A.Y, 0, 0), ConnectionPort.Auto, tgtBounds, arrow.TargetPort);
                newA = arrow.A;
            }

            if (Math.Abs(newA.X - arrow.A.X) > 0.5 || Math.Abs(newA.Y - arrow.A.Y) > 0.5 ||
                Math.Abs(newB.X - arrow.B.X) > 0.5 || Math.Abs(newB.Y - arrow.B.Y) > 0.5)
            {
                updated.Add(arrow with { A = newA, B = newB });
            }
        }

        if (updated.Count == 0) return;
        // A consequence of the edit it follows, so it adds no history step of its own; the
        // change it raises is ignored by the reentrancy guard, keeping undo to one step.
        _reconcilingArrows = true;
        try { _document.ApplyDerivedChange(currentDesktop, updated); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        { /* Degenerate connector geometry keeps its last valid anchors. */ }
        finally { _reconcilingArrows = false; }
        _save();
    }

}
