using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop.Overlays;

// The host alone translates WinForms input and owns native pointer capture.
internal sealed partial class OverviewManager
{
    private readonly CanvasToolController _tools = new();
    private readonly ZoneCanvasTool _zoneTool;
    private IReadOnlyList<IOverviewAnnotationLayer> _drawingLayers = Array.Empty<IOverviewAnnotationLayer>();

    public void SetCanvasTool(ICanvasTool? tool, IReadOnlyList<IOverviewAnnotationLayer>? layers = null)
    {
        CancelInteraction();
        if (tool != _backgroundTool) _backgroundTool?.Deselect();
        if (tool == null) _annotationTool?.SetMode(AnnotationMode.Select);
        _tools.SetTool(tool ?? _annotationRouter ?? _zoneTool);
        var attached = new List<IOverviewAnnotationLayer>();
        if (_tutorialLayer != null) attached.Add(_tutorialLayer);
        if (_kanbanLayer != null) attached.Add(_kanbanLayer);
        if (_annotationLayer != null) attached.Add(_annotationLayer);
        if (_missionCards != null) attached.Add(_missionCards);
        if (_dissolutionLayer != null) attached.Add(_dissolutionLayer);
        if (_composerLayer != null) attached.Add(_composerLayer);
        if (_selectionLayer != null) attached.Add(_selectionLayer);
        if (_interactionLayer != null) attached.Add(_interactionLayer);
        if (layers != null) attached.AddRange(layers);
        _drawingLayers = attached;
        foreach (var pass in _passes) pass.SetDrawingLayers(_drawingLayers);
        RefreshToolPreview();
    }

    // Keep Position in local pixels for input consumers. Card controls convert it to DIPs at hit testing.
    private CanvasPointer Pointer(OverviewOverlay pass, MouseEventArgs e)
    {
        var b = pass.Screen.Bounds;
        double dpi = pass.MonitorDpi / 96.0;
        var view = new CanvasViewTransform(_camera.X, _camera.Y, _camera.Zoom,
            new(b.X, b.Y, b.Width, b.Height), dpi, dpi);
        var modifiers = _dispatchInteractionKeys ?? Control.ModifierKeys;
        var flags = CanvasModifiers.None;
        if ((modifiers & Keys.Shift) != 0) flags |= CanvasModifiers.Shift;
        if ((modifiers & Keys.Control) != 0) flags |= CanvasModifiers.Control;
        if ((modifiers & Keys.Alt) != 0) flags |= CanvasModifiers.Alt;
        var button = e.Button switch
        {
            MouseButtons.Left => CanvasPointerButton.Left,
            MouseButtons.Middle => CanvasPointerButton.Middle,
            MouseButtons.Right => CanvasPointerButton.Right,
            _ => CanvasPointerButton.None
        };
        return new(_passes.IndexOf(pass), new(e.X, e.Y), button, flags, view);
    }

    private IReadOnlyList<WorldRect> ZoneMoveMembers(Guid id)
        => _zones?.MoveMembers(id) ?? Array.Empty<WorldRect>();

    private static IEnumerable<CanvasSelectionItem> SelectionZoneMembers(Guid id, IReadOnlyList<CanvasSelectionItem> all)
    {
        var group = CanvasSelection.Expand([new(CanvasItemKind.Project, id)], all);
        return all.Where(item => group.Contains(item.Key));
    }

    private void OnZoneToolCompleted(ZoneGestureResult result)
    {
        ApplyPointerCapture();
        if (result.Kind == ZoneGestureKind.Draw) ZoneDrawn?.Invoke(result.Bounds);
        else if (result.Kind == ZoneGestureKind.Move)
        {
            if (_annotationDocument != null && _placeholderWorkspace != null)
            {
                MoveSelection(new(SelectionZoneMembers(result.ZoneId, SelectionItems()).ToArray(), result.Dx, result.Dy));
            }
            else ZoneMoveRequested?.Invoke(result.ZoneId, result.Dx, result.Dy);
        }
        else if (result.Kind == ZoneGestureKind.Resize) ZoneResizeRequested?.Invoke(result.ZoneId, result.Bounds);
        RefreshZoneLayout();
    }

    private void ApplyPointerCapture()
    {
        for (int i = 0; i < _passes.Count; i++)
        {
            bool capture = _tools.CapturedSurface == i;
            if (_passes[i].Capture != capture) _passes[i].Capture = capture;
        }
    }

    public bool CancelInteraction()
    {
        CancelInertia();
        return CancelInteractionCore();
    }

    private bool CancelInteractionCore()
    {
        StopWindowNavigation();
        StopTutorialTravel();
        _thumbnails.CancelSettle();
        bool windowDrag = _tools.Kind == CanvasInteractionKind.Window;
        bool windowResize = _tools.Kind == CanvasInteractionKind.WindowResize;
        bool cancelled = CloseWindowPeek();
        cancelled |= CloseAgentContext();
        cancelled |= EndWindowInteraction();
        cancelled |= CancelWebResourcePlacement();
        cancelled |= CancelAnnotationEdit();
        cancelled |= _tools.Cancel(); // Clear owner before releasing native capture.
        _trayDrops.Clear();
        _dragIndex = -1;
        _resizeIndex = -1;
        _resizeEdge = WindowResizeEdge.None;
        _hoveredResizeWindow = IntPtr.Zero;
        _hoveredResizeEdge = WindowResizeEdge.None;
        ApplyPointerCapture();
        if ((windowDrag || windowResize) && !_disposed) _wm.Reproject(true);
        if (cancelled && !_disposed)
        {
            RefreshToolPreview();
            _visualFrames.Request();
        }
        return cancelled;
    }

    public void HandleEscape()
    {
        if (CloseAgentContext()) return;
        if (OwnsAgentPlugDrag)
        {
            CancelAgentPlugDrag();
            RefreshToolPreview();
            return;
        }
        if (TryOpenDesktopHandoffRecovery()) return;
        if (BackgroundEditorVisible) return;
        if (_disposed || TrySkipStartupIntro() || CurrentMode != OverviewMode.Zooming || PeekWorking) return;
        if (CloseWindowPeek(focus: true)) return;
        if (CancelWebResourcePlacement()) return;
        if (_agentSessionsDrawer?.State.IsOpen == true) { _agentSessionsDrawer.ClosePeek(); return; }
        if (_temporaryDrawer?.State.IsOpen == true) { _temporaryDrawer.ClosePeek(); return; }
        if (_backpack?.Panel.IsOpen == true) { SetInventoryVisible(false); return; }
        if (CloseSettingsPopup()) return;
        if (CloseMissionControl()) { FocusOverview(); return; }
        if (CloseActiveMenus()) return;
        if (_controlsPopup != null && _controlsPopup.Visible) { _controlsPopup.Hide(); FocusOverview(); return; }
        if (_backgroundTool?.SelectedId != null)
        {
            if (_backgroundTool.HasPendingInteraction) CancelInteraction();
            else EndBackgroundEditing();
            return;
        }
        if (_interactMode) { SetInteractMode(false); return; }
        if (EndWindowInteraction(focus: true)) return;
        if (StopTutorialTravel()) { RefreshTourUi();return; }
        if (_annotationEditor==null && _shapeEditor==null && _composerWindow==null && GuidedTutorialActive && !_tools.Active)
        { PauseGuidedTutorial();FocusOverview();return; }
        if (_composerWindow != null) { CancelCanvasComposer(); RefreshToolPreview(); FocusOverview(); return; }
        if (_annotationEditor != null || _shapeEditor != null) { CancelAnnotationEdit(); RefreshToolPreview(); FocusOverview(); return; }
        if (CancelInteraction()) return;
        if (Selection.Ids.Count > 0) { Selection.Clear(); _proximityCircle=null; RefreshToolPreview(); return; }
        if (_zoneTool.SelectedZoneId != null) { _zoneTool.Deselect(); RefreshToolPreview(); return; }
        if (_annotationTool is { Mode: not (AnnotationMode.Select or AnnotationMode.Navigate) }) { SelectAnnotationMode(AnnotationMode.Select); return; }
        TransitionTo(OverviewMode.Hidden);
    }
}
