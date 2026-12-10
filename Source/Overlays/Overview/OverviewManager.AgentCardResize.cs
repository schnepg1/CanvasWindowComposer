using System;
using System.Linq;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

// Manual card resizing with corner handles. The tool previews the new box while the pointer
// moves and writes one edit on release, so one drag is one undo step.
internal sealed partial class OverviewManager
{
    private readonly AgentCardResizeCanvasTool _agentCardResizeTool;
    private (Guid CardId, CanvasRect Bounds)? _agentCardResizePreview;

    private bool OwnsAgentCardResize => _agentCardResizeTool.HasPendingInteraction;

    /// <summary>A resize drag uses the light frame path of camera motion.</summary>
    private bool IsAgentCardResizeActive => !_disposed && _agentCardResizeTool.HasPendingInteraction;

    private AgentCardResizeTarget? ProbeAgentCardResize(CanvasPointer pointer)
    {
        if (_disposed || _annotationEditor != null || _shapeEditor != null) return null;
        if (_annotationTool?.Mode is not (AnnotationMode.Select or AnnotationMode.Navigate)) return null;
        return _agentCardController.HitResizeHandle(pointer, FocusedAgentCardId());
    }

    /// <summary>The one selected agent card. Only it shows and offers the corner handles.</summary>
    private Guid? FocusedAgentCardId()
    {
        var ids = Selection.Ids;
        if (ids.Count != 1) return null;
        var only = ids.First();
        if (only.Kind != CanvasItemKind.Annotation) return null;
        var id = only.Id;
        if (_annotationDocument is not { } document) return null;
        var desktop = _annotationDesktop();
        return document.Items.FirstOrDefault(item => item.Id == id && item.DesktopId == desktop
            && !item.InInventory && MissionAgentCard.IsCard(item))?.Id;
    }

    private void PreviewAgentCardResize(AgentCardResizeTarget target, CanvasRect? bounds)
    {
        _agentCardResizePreview = bounds is { } resized ? (target.CardId, resized) : null;
        // A running drag repaints through the pointer handler, which also rebuilds the frame.
        // A cancel has no pointer move behind it, so it asks for one frame here.
        if (!_disposed && !_agentCardResizeTool.HasPendingInteraction) _visualFrames.Request();
    }

    private void CommitAgentCardResize(AgentCardResizeTarget target, CanvasRect bounds)
    {
        _agentCardResizePreview = null;
        if (_disposed) return;
        if (!_agentCardController.ApplyCardBounds(target.CardId, bounds))
        {
            _visualFrames.Request();
            return;
        }
        // A card too short for the drawer closes it instead of showing a clipped terminal.
        if (!AgentCardController.KeepsTerminalDrawer(bounds)) CloseAgentTerminalOverlay(target.CardId);
        SaveAndReconcileAgentCards();
        UpdateTerminalOverlaysPlacement();
        _visualFrames.Request();
    }

    /// <summary>Shows or hides the corner resize handles on the selected agent card.</summary>
    internal void ToggleAgentCardResizeHandles()
    {
        if (_disposed || !AgentCardScale.ToggleResizeHandles()) return;
        _visualFrames.Request();
    }
}
