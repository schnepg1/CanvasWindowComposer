using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private readonly List<DrawerDragFeedback> _drawerDragFeedback = new();

    private void AttachDrawerDragFeedback(DrawerRowDrag drag, bool inventory)
    {
        _drawerDragFeedback.Add(new(drag, (id, point) => PreviewDrawerLanding(id, inventory, point),
            id => _placeholderWorkspace?.Document.Items.FirstOrDefault(i => i.Id == id) is { } item
                ? (item.Name.Length > 0 ? item.Name : item.Title)
                : (_annotationDocument?.Items.FirstOrDefault(a => a.Id == id && !HiddenByPlugDocking(a)) is { } note
                    ? (string.IsNullOrWhiteSpace(note.Text) ? "Note" : note.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Note")
                    : "Window"), new CanvasPlacementFeedbackView(_screens)));
        drag.Moved += position => SetOtherDrawerDropTarget(inventory, IsOtherDrawerTarget(inventory, position.Screen));
        drag.HeldChanged += held => { if (!held) SetOtherDrawerDropTarget(inventory, false); };
    }

    private bool IsOtherDrawerTarget(bool inventory, Point screen)
        => inventory
            ? _temporaryDrawer?.ContainsScreenPoint(screen.X, screen.Y) == true
            : _backpack?.ContainsScreenPoint(screen.X, screen.Y) == true;

    private void SetOtherDrawerDropTarget(bool inventory, bool active)
    {
        if (inventory) _temporaryDrawer?.SetDropTarget(active);
        else _backpack?.Panel.SetDropTarget(active);
    }

    /// <summary>Transfer the dragged item between the two drawers instead of placing it on the canvas.</summary>
    private bool TryCrossDrawerDrop(Guid id, bool inventory, Point screen)
    {
        if (_placeholderWorkspace == null || !IsOtherDrawerTarget(inventory, screen)) return false;
        if (_annotationDocument?.Items.Any(a => a.Id == id) == true) return false;
        if (inventory)
        {
            bool moved = _placeholderWorkspace.MoveInventoryToTemporaryArea(id);
            _backpack?.Panel.SetHint(moved
                ? "Moved to the temporary area. It is no longer kept in the backpack."
                : _placeholderWorkspace.Status ?? "This item stays in your backpack.");
        }
        else
        {
            bool collected = _placeholderWorkspace.CollectInInventory(id);
            _temporaryDrawer?.Panel.SetHint(collected
                ? "Moved to the backpack."
                : _placeholderWorkspace.Status ?? "This window stays in the temporary area.");
        }
        return true;
    }

    private bool TryDrawerDropTarget(Guid id, bool inventory, Point? screen, out ArrivalViewport viewport, out double? x, out double? y)
    {
        viewport = InventoryViewport(); x = y = null;
        var item = _placeholderWorkspace?.Document.Items.FirstOrDefault(i => i.Id == id);
        WorldRect bounds;
        if (item != null)
        {
            bounds = item.Bounds;
        }
        else if (_annotationDocument?.Items.FirstOrDefault(a => a.Id == id && !HiddenByPlugDocking(a)) is { } note)
        {
            bounds = new WorldRect
            {
                X = Math.Min(note.A.X, note.B.X),
                Y = Math.Min(note.A.Y, note.B.Y),
                W = Math.Max(AnnotationCanvasTool.MinimumTextCardWidth, Math.Abs(note.B.X - note.A.X)),
                H = Math.Max(AnnotationCanvasTool.MinimumTextCardHeight, Math.Abs(note.B.Y - note.A.Y)),
                InInventory = true
            };
        }
        else if (_placeholderWorkspace?.Document.Zones.FirstOrDefault(z => z.Id == id) is { } zone)
        {
            bounds = zone.Bounds with { InInventory = true };
        }
        else return false;

        if (screen is not { } point) return true;
        if (!CanvasPlacementGeometry.TryWorldAnchor(viewport, point, bounds, !inventory, out var wx, out var wy)) return false;
        x = wx; y = wy;
        return true;
    }

    internal WindowRect? PreviewDrawerLanding(Guid id, bool inventory, Point screen)
    {
        if (_disposed || _placeholderWorkspace == null || IsOtherDrawerTarget(inventory, screen)
            || !TryDrawerDropTarget(id, inventory, screen, out var view, out var x, out var y)) return null;
        WorldRect placed;
        bool found = false;
        if (_annotationDocument?.Items.FirstOrDefault(a => a.Id == id && !HiddenByPlugDocking(a)) is { } note)
        {
            var noteBounds = new WorldRect
            {
                X = Math.Min(note.A.X, note.B.X),
                Y = Math.Min(note.A.Y, note.B.Y),
                W = Math.Max(AnnotationCanvasTool.MinimumTextCardWidth, Math.Abs(note.B.X - note.A.X)),
                H = Math.Max(AnnotationCanvasTool.MinimumTextCardHeight, Math.Abs(note.B.Y - note.A.Y)),
                InInventory = true
            };
            found = NearbyWindowPlacement.TryPlace(noteBounds, view, _placeholderWorkspace.InventoryPlacementObstacles(id), out placed, x, y);
        }
        else if (_placeholderWorkspace.Document.Zones.FirstOrDefault(z => z.Id == id) is { } zone)
        {
            var viewportScreen = view.Screens.FirstOrDefault();
            double screenW = viewportScreen.Width > 0 ? viewportScreen.Width : 1920;
            double screenH = viewportScreen.Height > 0 ? viewportScreen.Height : 1080;
            double targetX = x ?? (view.Camera.X + (screenW / view.Camera.Zoom - zone.Bounds.W) / 2);
            double targetY = y ?? (view.Camera.Y + (screenH / view.Camera.Zoom - zone.Bounds.H) / 2);
            placed = zone.Bounds with { X = targetX, Y = targetY, InInventory = false };
            found = true;
        }
        else
        {
            found = inventory ? _placeholderWorkspace.TryPreviewInventoryDrop(id, view, out placed, x, y)
                : _placeholderWorkspace.TryPreviewTemporaryDrop(id, view, out placed, x, y);
        }
        if (!found) return null;
        return CanvasPlacementGeometry.Project(placed, view.Camera, CurrentMode == OverviewMode.Hidden);
    }

    private void CancelDrawerDrags(OverviewMode from, OverviewMode to)
    {
        _backpack?.Panel.Drag.Cancel(); _temporaryDrawer?.Panel.Drag.Cancel();
        SetOtherDrawerDropTarget(inventory: true, active: false);
        SetOtherDrawerDropTarget(inventory: false, active: false);
    }

    private void DisposeDrawerDragFeedback()
    {
        foreach (var feedback in _drawerDragFeedback) feedback.Dispose();
        _drawerDragFeedback.Clear();
        SetOtherDrawerDropTarget(inventory: true, active: false);
        SetOtherDrawerDropTarget(inventory: false, active: false);
    }
}
