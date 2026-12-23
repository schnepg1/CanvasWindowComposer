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
        _kanbanBoardDragTool = new(ProbeInlineKanbanTask, ProbeInlineKanbanResize,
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

    private KanbanInlineCardHit? ProbeInlineKanbanTask(CanvasPointer pointer)
    {
        if (!CanInteractWithInlineKanban || pointer.Button != CanvasPointerButton.Left
            || pointer.Modifiers != CanvasModifiers.None) return null;
        // A text card drawn above the board keeps its own drag; the board hit must not steal it.
        if (_annotationTool?.Hit(pointer) != null) return null;
        var world = pointer.World;
        if (InlineKanbanBoardAt(world) is not { } boardAt) return null;
        double localX = world.X - boardAt.Zone.Bounds.X;
        double localY = world.Y - boardAt.Zone.Bounds.Y;
        if (boardAt.Layout.HitResizeHandle(localX, localY)) return null;
        return boardAt.Layout.FindTask(localX, localY) is { } card
            ? new KanbanInlineCardHit(boardAt.Zone.Id, card.TaskId, card.Title) : null;
    }

    private KanbanInlineResizeHit? ProbeInlineKanbanResize(CanvasPointer pointer)
    {
        if (!CanInteractWithInlineKanban
            || pointer.Button is not (CanvasPointerButton.Left or CanvasPointerButton.None)
            || pointer.Modifiers != CanvasModifiers.None) return null;
        if (_annotationTool?.Hit(pointer) != null) return null;
        var world = pointer.World;
        if (InlineKanbanBoardAt(world) is not { } boardAt) return null;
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

    private void DropInlineKanbanTask(KanbanInlineCardHit source, CanvasPoint world)
    {
        if (CurrentMode != OverviewMode.Zooming || _annotationDocument == null || _placeholderWorkspace == null) return;
        if (InlineKanbanBoardAt(world) is { } boardAt && boardAt.Zone.Id == source.ProjectId) return;
        var board = _placeholderWorkspace.Kanban.GetBoard(source.ProjectId);
        var task = board?.Tasks.FirstOrDefault(candidate => candidate.Id == source.TaskId);
        if (task == null)
        {
            _annotationError = "The selected task no longer exists.";
            RefreshToolPreview();
            return;
        }
        if (!AnnotationDocument.ValidPoint(world))
        {
            _annotationError = "Drop the task inside the canvas limits.";
            RefreshToolPreview();
            return;
        }
        string text = KanbanCardTransfer.ToTextCardText(task);
        var result = _placeholderWorkspace.Kanban.DeleteTask(source.ProjectId, source.TaskId);
        if (!result.Success && result.Error != KanbanError.PersistenceFailed)
        {
            _annotationError = result.Message;
            RefreshToolPreview();
            return;
        }
        try
        {
            CreateTextCardFromKanban(world, text);
            _annotationError = result.Success ? null : result.Message;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _annotationError = ex.Message;
        }
        RefreshToolPreview();
    }

    private void CreateTextCardFromKanban(CanvasPoint world, string text)
    {
        double width = AnnotationCanvasTool.DefaultTextCardWidth;
        double height = AnnotationCanvasTool.DefaultTextCardHeight;
        double x = Math.Clamp(world.X - width / 2, -9_000_000, 9_000_000);
        double y = Math.Clamp(world.Y - height / 2, -9_000_000, 9_000_000);
        var desktop = _annotationDesktop();
        var item = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
            new CanvasPoint(x, y), new CanvasPoint(x + width, y + height),
            Color: _annotationTool?.Color ?? "#FBBF24",
            Stroke: _annotationTool?.Stroke ?? 3,
            Text: text,
            FontSize: _annotationTool?.FontSize ?? AnnotationDocument.DefaultFontSize,
            TextAlign: _annotationTool?.TextAlign ?? AnnotationTextAlign.Left,
            Emphasis: _annotationTool?.Emphasis ?? AnnotationTextEmphasis.Normal,
            CardFill: _annotationTool?.CardFill ?? AnnotationCardFill.Solid);
        _annotationDocument!.ApplyBatch(_annotationDocument.Revision, desktop, new[] { item });
        Selection.Replace(new[] { new CanvasItemId(CanvasItemKind.Annotation, item.Id) });
        _annotationTool?.Select(item.Id);
    }

    /// <summary>Turns a dragged text card into a Backlog task when dropped on an inline board.</summary>
    private bool TryConvertTextCardToKanbanTask(CanvasSelectionMove move)
    {
        if (_annotationDocument == null || _placeholderWorkspace == null || move.Before.Count != 1) return false;
        var before = move.Before[0];
        if (before.Key.Kind != CanvasItemKind.Annotation) return false;
        var desktop = _annotationDesktop();
        var textCard = _annotationDocument.Items.FirstOrDefault(item => item.Id == before.Key.Id
            && item.DesktopId == desktop && item.Kind == AnnotationKind.Text
            && item.AgentTaskId.Length == 0 && item.AgentRole.Length == 0
            && !item.InInventory && !HiddenByPlugDocking(item));
        if (textCard == null || string.IsNullOrWhiteSpace(textCard.Text)) return false;
        var bounds = new CanvasRect(textCard.Bounds.X + move.Dx, textCard.Bounds.Y + move.Dy,
            textCard.Bounds.Width, textCard.Bounds.Height);
        var dropPoint = move.DropPoint ?? CanvasSelection.Center(bounds);
        if (InlineKanbanBoardAt(dropPoint) is not { } target) return false;

        var draft = KanbanCardTransfer.FromTextCard(textCard.Text);
        var result = _placeholderWorkspace.Kanban.CreateTask(target.Zone.Id, draft, out _);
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

    private ZoneView? InlineKanbanZoneAt(CanvasPoint world)
    {
        if (_zones == null) return null;
        ZoneView? best = null;
        double bestArea = double.MaxValue;
        foreach (var zone in _zones.Items)
        {
            if (zone.IsMission || zone.IsTemporaryArea) continue;
            if (!KanbanInlineLayout.ZoneFits(zone.Bounds.W, zone.Bounds.H)) continue;
            if (world.X < zone.Bounds.X || world.Y < zone.Bounds.Y
                || world.X > zone.Bounds.X + zone.Bounds.W || world.Y > zone.Bounds.Y + zone.Bounds.H) continue;
            double area = zone.Bounds.W * zone.Bounds.H;
            if (area < bestArea || (area == bestArea && best != null && zone.Id.CompareTo(best.Id) < 0))
            {
                best = zone;
                bestArea = area;
            }
        }
        return best;
    }

    private (ZoneView Zone, KanbanInlineBoard Layout)? InlineKanbanBoardAt(CanvasPoint world)
    {
        var zone = InlineKanbanZoneAt(world);
        if (zone == null || _placeholderWorkspace == null) return null;
        var board = _placeholderWorkspace.Kanban.GetBoard(zone.Id);
        if (!KanbanInlineLayout.TryLayout(zone.Bounds.W, zone.Bounds.H, PreferredBoardSize(zone.Id),
            board, out var layout)) return null;
        return layout.Area.Contains(world.X - zone.Bounds.X, world.Y - zone.Bounds.Y) ? (zone, layout) : null;
    }
}
