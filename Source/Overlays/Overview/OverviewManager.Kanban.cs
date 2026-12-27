using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CanvasDesktop.CanvasView;
using CanvasDesktop.Kanban;

namespace CanvasDesktop.Overlays;

// Inline project Kanban board: task cards live inside regular project areas that are
// large enough. The pure layout and text mapping live in Modules/Kanban.
internal sealed partial class OverviewManager
{
    private KanbanBoardSizeStore? _kanbanBoardSizes;
    private KanbanBoardDragTool? _kanbanBoardDragTool;
    private ProjectKanbanLayer? _kanbanLayer;

    private void AttachKanban(string annotationPath)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(annotationPath))!;
        _kanbanBoardSizes = new(Path.Combine(folder, "kanban-board-sizes.json"));
        _kanbanBoardDragTool = new(ProbeInlineKanbanHit, ProbeInlineKanbanResize, QueueKanbanClick,
            DropInlineKanbanTask, ResizeInlineKanban, SaveKanbanBoardSizes);
    }

    private KanbanInlineSize? PreferredBoardSize(Guid projectId)
    {
        if (_kanbanBoardSizes != null && _kanbanBoardSizes.TryGet(projectId, out var size)) return size;
        return null;
    }

    private void OnKanbanChanged()
    {
        if (_disposed || CurrentMode == OverviewMode.Hidden) return;
        _kanbanLayer?.Invalidate();
        ReconcileVisuals();
    }

    private bool CanInteractWithInlineKanban => _zones != null && _placeholderWorkspace != null
        && CurrentMode == OverviewMode.Zooming && !IsStartupIntroActive
        && _annotationTool?.Mode is AnnotationMode.Select or AnnotationMode.Navigate;

    private KanbanInlineHit? ProbeInlineKanbanHit(CanvasPointer pointer)
    {
        if (!CanInteractWithInlineKanban || pointer.Button != CanvasPointerButton.Left
            || pointer.Modifiers != CanvasModifiers.None) return null;
        // A text card drawn above the board keeps its own drag; the board hit must not steal it.
        if (_annotationTool?.Hit(pointer) != null) return null;
        var world = pointer.World;
        if (InlineKanbanZoneAt(world, pointer.View) is not { } zone) return null;
        double localX = world.X - zone.Bounds.X;
        double localY = world.Y - zone.Bounds.Y;
        if (KanbanInlineLayout.ToggleRect(zone.Bounds.W, zone.Bounds.H).Contains(localX, localY))
            return new KanbanInlineHit(zone.Id, KanbanInlineAction.ToggleBoard, default);
        if (!zone.KanbanVisible) return null;
        var board = _placeholderWorkspace!.Kanban.GetBoard(zone.Id);
        if (!KanbanInlineLayout.TryLayout(zone.Bounds.W, zone.Bounds.H, PreferredBoardSize(zone.Id),
            board, out var layout)) return null;
        return layout.Area.Contains(localX, localY)
            ? KanbanInlineHit.At(zone.Id, layout, localX, localY) : null;
    }

    internal event Action<KanbanInlineHit>? KanbanClickRequested;
    private System.Windows.Window? _kanbanDialog;

    private void QueueKanbanClick(KanbanInlineHit hit)
    {
        // The pointer host releases native capture after PointerUp returns.
        if (_passes.Count == 0 || _passes[0].IsDisposed) return;
        _passes[0].BeginInvoke((Action)(() =>
        {
            if (_disposed || !CanInteractWithInlineKanban || _tools.Active || HasBlockingModalOrDropdownUi) return;
            KanbanClickRequested?.Invoke(hit);
        }));
    }

    internal void ShowKanbanDialog(System.Windows.Window dialog)
    {
        var helper = new System.Windows.Interop.WindowInteropHelper(dialog);
        if (helper.Owner == IntPtr.Zero)
        {
            var pointer = System.Windows.Forms.Cursor.Position;
            helper.Owner = _passes.Find(pass => pass.Visible && pass.Bounds.Contains(pointer))?.Handle ?? CanvasPanelOwner;
        }
        _kanbanDialog = dialog;
        try { ShowCanvasModal(dialog); }
        finally { _kanbanDialog = null; }
    }

    private KanbanInlineResizeHit? ProbeInlineKanbanResize(CanvasPointer pointer)
    {
        if (!CanInteractWithInlineKanban
            || pointer.Button is not (CanvasPointerButton.Left or CanvasPointerButton.None)
            || pointer.Modifiers != CanvasModifiers.None) return null;
        if (_annotationTool?.Hit(pointer) != null) return null;
        var world = pointer.World;
        if (InlineKanbanBoardAt(world, pointer.View) is not { } boardAt) return null;
        double localX = world.X - boardAt.Zone.Bounds.X;
        double localY = world.Y - boardAt.Zone.Bounds.Y;
        return boardAt.Layout.HitResizeHandle(localX, localY)
            ? new KanbanInlineResizeHit(boardAt.Zone.Id, boardAt.Layout.Area.Width, boardAt.Layout.Area.Height)
            : null;
    }

    private void ResizeInlineKanban(Guid projectId, double width, double height)
    {
        if (_disposed || CurrentMode == OverviewMode.Hidden || _kanbanBoardSizes == null) return;
        var size = KanbanInlineLayout.ClampPreferredSize(width, height);
        if (_zones?.Items.FirstOrDefault(zone => zone.Id == projectId) is { } zone)
            size = KanbanInlineLayout.ResolveSize(zone.Bounds.W, zone.Bounds.H, size);
        if (_kanbanBoardSizes.TryGet(projectId, out var existing) && existing == size) return;
        if (!_kanbanBoardSizes.Set(projectId, size)) return;
        _kanbanLayer?.Invalidate();
        ReconcileVisuals();
    }

    private void SaveKanbanBoardSizes()
    {
        if (_kanbanBoardSizes == null || _kanbanBoardSizes.Save()) return;
        _annotationError = _kanbanBoardSizes.Status ?? "Kanban board size could not be saved.";
        RefreshToolPreview();
    }

    private KanbanDropTarget? KanbanDropAt(CanvasPoint world, CanvasViewTransform? view, Guid? sourceProject = null, KanbanTaskView? task = null)
    {
        if (InlineKanbanBoardAt(world, view) is not { } target) return null;
        return KanbanDropTarget.Resolve(target.Zone.Id, target.Layout,
            world.X - target.Zone.Bounds.X, world.Y - target.Zone.Bounds.Y, sourceProject, task);
    }

    private KanbanDropTarget? PreviewKanbanDrop()
    {
        if (_kanbanBoardDragTool?.Preview is { } drag)
        {
            var task = _placeholderWorkspace?.Kanban.GetBoard(drag.ProjectId)?.Tasks
                .FirstOrDefault(candidate => candidate.Id == drag.TaskId);
            return KanbanDropAt(drag.World, drag.Pointer.View, drag.ProjectId, task);
        }
        return _selectionTool?.MovePreview is { DropPoint: { } world } move && KanbanTextSource(move) != null
            ? KanbanDropAt(world, move.Pointer?.View) : null;
    }

    private void DropInlineKanbanTask(KanbanInlineHit source, CanvasPointer pointer)
    {
        var world = pointer.World;
        if (CurrentMode != OverviewMode.Zooming || _annotationDocument == null || _placeholderWorkspace == null) return;
        var board = _placeholderWorkspace.Kanban.GetBoard(source.ProjectId);
        var task = board?.Tasks.FirstOrDefault(candidate => candidate.Id == source.TaskId);
        if (task == null)
        {
            _annotationError = "The selected task no longer exists.";
            RefreshToolPreview();
            return;
        }
        if (KanbanDropAt(world, pointer.View, source.ProjectId, task) is { } target)
        {
            _annotationError = target.Move(_placeholderWorkspace.Kanban, task);
            RefreshToolPreview();
            return;
        }
        if (!AnnotationDocument.ValidPoint(world))
        {
            _annotationError = "Drop the task inside the canvas limits.";
            RefreshToolPreview();
            return;
        }
        try
        {
            var item = BuildTextCardFromKanban(world, KanbanCardTransfer.ToTextCardText(task));
            var result = TransferTaskToCanvas(_placeholderWorkspace.Kanban, source, _annotationDocument, item);
            _annotationError = result.Message;
            if (result.Success || result.Error == KanbanError.PersistenceFailed)
            {
                Selection.Replace(new[] { new CanvasItemId(CanvasItemKind.Annotation, item.Id) });
                _annotationTool?.Select(item.Id);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _annotationError = ex.Message;
        }
        RefreshToolPreview();
    }

    internal static KanbanResult TransferTaskToCanvas(IKanbanCommands commands, KanbanInlineHit source,
        AnnotationDocument document, CanvasAnnotation item)
    {
        // Check the destination before removing the source, including the document-wide annotation limit.
        if (document.Items.Count >= AnnotationDocument.MaximumItems)
            return KanbanResult.Failed(KanbanError.LimitReached, "The canvas is full. Remove a card before moving this task.");
        AnnotationDocument.Validate(document.Items.Append(item));
        var result = commands.DeleteTask(source.ProjectId, source.TaskId);
        if (result.Success || result.Error == KanbanError.PersistenceFailed)
            document.ApplyBatch(document.Revision, item.DesktopId, [item]);
        return result;
    }

    private CanvasAnnotation BuildTextCardFromKanban(CanvasPoint world, string text)
    {
        double width = AnnotationCanvasTool.DefaultTextCardWidth;
        double height = AnnotationCanvasTool.DefaultTextCardHeight;
        double x = Math.Clamp(world.X - width / 2, -9_000_000, 9_000_000);
        double y = Math.Clamp(world.Y - height / 2, -9_000_000, 9_000_000);
        var desktop = _annotationDesktop();
        return new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
            new CanvasPoint(x, y), new CanvasPoint(x + width, y + height),
            Color: _annotationTool?.Color ?? "#FBBF24",
            Stroke: _annotationTool?.Stroke ?? 3,
            Text: text,
            FontSize: _annotationTool?.FontSize ?? AnnotationDocument.DefaultFontSize,
            TextAlign: _annotationTool?.TextAlign ?? AnnotationTextAlign.Left,
            Emphasis: _annotationTool?.Emphasis ?? AnnotationTextEmphasis.Normal,
            CardFill: _annotationTool?.CardFill ?? AnnotationCardFill.Solid);
    }

    private CanvasAnnotation? KanbanTextSource(CanvasSelectionMove move)
    {
        if (_annotationDocument == null || move.Before.Count != 1) return null;
        var before = move.Before[0];
        if (before.Key.Kind != CanvasItemKind.Annotation) return null;
        var desktop = _annotationDesktop();
        var textCard = _annotationDocument.Items.FirstOrDefault(item => item.Id == before.Key.Id
            && item.DesktopId == desktop && item.Kind == AnnotationKind.Text
            && item.AgentTaskId.Length == 0 && item.AgentRole.Length == 0
            && !item.InInventory && !HiddenByPlugDocking(item));
        return string.IsNullOrWhiteSpace(textCard?.Text) ? null : textCard;
    }

    private bool TryConvertTextCardToKanbanTask(CanvasSelectionMove move)
    {
        if (_placeholderWorkspace == null || KanbanTextSource(move) is not { } textCard) return false;
        var desktop = _annotationDesktop();
        var bounds = new CanvasRect(textCard.Bounds.X + move.Dx, textCard.Bounds.Y + move.Dy,
            textCard.Bounds.Width, textCard.Bounds.Height);
        var dropPoint = move.DropPoint ?? CanvasSelection.Center(bounds);
        if (KanbanDropAt(dropPoint, move.Pointer?.View) is not { } target) return false;
        if (target.Error != null || target.Column == null)
        {
            _annotationError = target.Error;
            RefreshToolPreview();
            return true;
        }

        var draft = KanbanCardTransfer.FromTextCard(textCard.Text);
        var result = _placeholderWorkspace.Kanban.CreateTaskAtStatus(target.ProjectId, draft, target.Column.Status, out _, target.InsertionIndex);
        if (!result.Success && result.Error != KanbanError.PersistenceFailed)
        {
            _annotationError = result.Message;
            RefreshToolPreview();
            return true;
        }
        DeleteAnnotationsWithDissolution(desktop, new[] { textCard.Id });
        Selection.Replace(Selection.Ids.Where(id => id != new CanvasItemId(CanvasItemKind.Annotation, textCard.Id)).ToArray());
        _annotationError = result.Success ? null : result.Message;
        RefreshToolPreview();
        return true;
    }

    private static KanbanInlineLod InlineKanbanLod(ZoneView zone, CanvasViewTransform? view)
    {
        if (view is not { } projection) return KanbanInlineLod.Hidden;
        return KanbanInlineLayout.GetLod(zone.Bounds.W * projection.Zoom / projection.DpiX,
            zone.Bounds.H * projection.Zoom / projection.DpiY);
    }

    private ZoneView? InlineKanbanZoneAt(CanvasPoint world, CanvasViewTransform? view)
    {
        if (_zones == null || view == null) return null;
        ZoneView? best = null;
        double bestArea = double.MaxValue;
        foreach (var zone in _zones.Items)
        {
            if (zone.IsMission || zone.IsTemporaryArea) continue;
            if (world.X < zone.Bounds.X || world.Y < zone.Bounds.Y
                || world.X > zone.Bounds.X + zone.Bounds.W || world.Y > zone.Bounds.Y + zone.Bounds.H) continue;
            // Toggle and board hit testing use the same zoom LOD as painting.
            if (InlineKanbanLod(zone, view) != KanbanInlineLod.Detailed) continue;
            double area = zone.Bounds.W * zone.Bounds.H;
            if (area < bestArea || (area == bestArea && best != null && zone.Id.CompareTo(best.Id) < 0))
            {
                best = zone;
                bestArea = area;
            }
        }
        return best;
    }

    private (ZoneView Zone, KanbanInlineBoard Layout)? InlineKanbanBoardAt(CanvasPoint world, CanvasViewTransform? view)
    {
        var zone = InlineKanbanZoneAt(world, view);
        if (zone == null || _placeholderWorkspace == null || !zone.KanbanVisible) return null;
        var board = _placeholderWorkspace.Kanban.GetBoard(zone.Id);
        if (!KanbanInlineLayout.TryLayout(zone.Bounds.W, zone.Bounds.H, PreferredBoardSize(zone.Id),
            board, out var layout)) return null;
        return layout.Area.Contains(world.X - zone.Bounds.X, world.Y - zone.Bounds.Y) ? (zone, layout) : null;
    }
}
