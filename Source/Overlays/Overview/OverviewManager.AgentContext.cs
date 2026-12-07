using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using CanvasDesktop.CanvasView;
using Point = System.Windows.Point;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private AgentContextRadiusSession? _agentContextSession;
    private AgentContextRadiusSession? _committingAgentContext;
    private OverviewOverlay? _agentContextOpeningPass;
    private string? _agentContextError;
    private (OverviewOverlay Pass, CanvasPointer Pointer, AgentCableKey Key, AgentContextHeader Header)? _agentContextHover;
    private (OverviewOverlay Pass, System.Drawing.Point Point, MouseButtons Button)? _agentContextClick;
    private MouseButtons _agentContextConsumedButtons;
    private readonly HashSet<Keys> _agentContextConsumedKeys = [];

    private (AgentCableKey Key, AgentContextHeader Header, AgentPlugNodeLayout Layout)? PickContextHeader(
        OverviewOverlay pass, CanvasPointer pointer)
    {
        var point = AgentTrayDropSession.TrayPointerDip(pointer);
        if (OutsideTrayViewport(pass, pointer.View, point)
            || _agentCardController.HitPlugTarget(pointer, _gestureClock.TickCount64,
                SampleAgentPlugs, VisualAgentCardBounds) != default) return null;
        // As with tray input, the first node in reverse paint order owns the point.
        var zones = TrayZones(pass, pointer.View);
        for (int i = zones.Length - 1; i >= 0; i--)
        {
            var zone = zones[i];
            if (!zone.Node.Contains(point)) continue;
            if (!zone.Active || zone.Key.Kind != AgentPlugKind.Context) return null;
            var layout = ContextNodeLayout(zone.Key, pointer.View);
            if (layout.Search.Contains(point)) return (zone.Key, AgentContextHeader.Search, layout);
            if (layout.Pinboard.Contains(point)) return (zone.Key, AgentContextHeader.Pinboard, layout);
            return null;
        }
        return null;
    }

    private AgentPlugNodeLayout ContextNodeLayout(AgentCableKey key, CanvasViewTransform view) =>
        AgentPlugNodeLayout.For(_cablePoses.First(pose => pose.Key == key), view);

    private static CanvasPoint ContextDefaultCenter(AgentPlugNodeLayout layout, CanvasViewTransform view, CanvasRect owner)
    {
        var anchor = view.LocalToWorld(view.DipToLocal(new CanvasPoint(layout.Anchor.X, layout.Anchor.Y)));
        return AnnotationDocument.ValidPoint(anchor) ? anchor : new(owner.X + owner.Width / 2, owner.Y + owner.Height / 2);
    }

    private bool ObserveAgentContextHover(CanvasPointer pointer)
    {
        if (!_cablePoses.Any(pose => pose.Key.Kind == AgentPlugKind.Context)
            || !TrayEnvironmentReady || _annotationEditor != null || _tools.Active
            || ProjectAgentPlugPointer(pointer) is not { } target
            || PickContextHeader(target.Pass, target.Pointer) is not { } hit)
        {
            ClearAgentContextHover();
            return false;
        }

        var next = (target.Pass, target.Pointer, hit.Key, hit.Header);
        if (_agentContextHover is not { } current || current.Pass != next.Pass
            || current.Key != next.Key || current.Header != next.Header) _visualFrames.Request();
        _agentContextHover = next;
        return true;
    }

    private void ClearAgentContextHover(OverviewOverlay? pass = null)
    {
        if (_agentContextHover is not { } hover || (pass != null && hover.Pass != pass)) return;
        _agentContextHover = null;
        _visualFrames.Request();
    }

    private (AgentCableKey Key, AgentContextHeader Header)? ContextHoverForFrame()
    {
        if (_agentContextHover is not { } hover) return null;
        if (hover.Pass.Visible && TrayEnvironmentReady && !_tools.Active && _annotationEditor == null)
        {
            var pointer = hover.Pointer with { View = AgentPlugView(hover.Pass, SceneCamera) };
            var hit = PickContextHeader(hover.Pass, pointer);
            if (hit?.Key == hover.Key && hit?.Header == hover.Header) return (hover.Key, hover.Header);
        }
        _agentContextHover = null;
        return null;
    }

    private ImmutableArray<AgentContextCircle> ContextCirclesForFrame((AgentCableKey Key, AgentContextHeader Header)? hover)
    {
        if (_agentContextSession != null || !_cablePoses.Any(pose => pose.Key.Kind == AgentPlugKind.Context)) return [];
        var circles = ImmutableArray.CreateBuilder<AgentContextCircle>();
        var seen = new HashSet<AgentCableKey>();
        foreach (var pass in _passes.Where(pass => pass.Visible))
        {
            var view = AgentPlugView(pass, SceneCamera);
            var zones = TrayZones(pass, view);
            for (int i = 0; i < zones.Length; i++)
            {
                var zone = zones[i];
                if (zone.Key.Kind != AgentPlugKind.Context || !zone.Active || seen.Contains(zone.Key)
                    || _agentCardController.ActiveTray(zone.Key) is not { } target) continue;
                bool highlighted = hover?.Key == zone.Key;
                if (!highlighted && !target.Slot.ContextRadius.HasValue) continue;
                if (!HasExposedAgentNodeArea(pass, view, zone.Node, zones, i)) continue;
                seen.Add(zone.Key);
                var center = target.Slot.ContextCenter is { } stored && AnnotationDocument.ValidPoint(stored)
                    ? stored : ContextDefaultCenter(ContextNodeLayout(zone.Key, view), view, target.Owner.Bounds);
                circles.Add(new(center, AgentContextRadiusSession.ReadRadius(target.Slot.ContextRadius), highlighted));
            }
        }
        return circles.ToImmutable();
    }

    private static AgentContextPanelLayout ContextPanel(OverviewOverlay pass, CanvasViewTransform view)
    {
        var area = System.Drawing.Rectangle.Intersect(pass.Screen.Bounds, pass.Screen.WorkingArea);
        var dip = view.LocalToDip(new CanvasRect(area.X - view.Monitor.X, area.Y - view.Monitor.Y, area.Width, area.Height));
        return AgentContextPanelLayout.Create(new Rect(dip.X, dip.Y, dip.Width, dip.Height));
    }

    private AgentContextPointerTarget? ProjectContextGesture(CanvasPointer pointer)
    {
        if (_agentContextSession is not { } session || ProjectAgentPlugPointer(pointer) is not { } target) return null;
        var projected = target.Pointer;
        var point = AgentTrayDropSession.TrayPointerDip(projected);
        var panelHit = target.Pass == _agentContextOpeningPass
            ? ContextPanel(target.Pass, projected.View).Hit(point) : AgentContextPanelHit.None;
        return new(projected.SurfaceId, projected.World, panelHit,
            AgentContextRadiusOverlay.HitHandle(session.Center, projected.View, point));
    }

    private bool RouteAgentContextDown(OverviewOverlay pass, MouseEventArgs e)
    {
        if (IsRepeatedAgentContextClick(pass, e))
        {
            _agentContextConsumedButtons |= e.Button;
            return true;
        }

        var pointer = Pointer(pass, e);
        if (_agentContextSession != null)
        {
            RememberContextPress(pass, e);
            if (ValidateAgentContext() && e.Clicks <= 1 && _tools.TryBeginTool(pointer, _agentContextSession!))
            {
                ApplyPointerCapture();
                RefreshToolPreview();
            }
            return true;
        }

        _agentContextClick = null;
        _agentContextConsumedButtons &= ~e.Button;
        if (e.Clicks > 1 || pointer.Button != CanvasPointerButton.Left || pointer.Modifiers != CanvasModifiers.None
            || !_cablePoses.Any(pose => pose.Key.Kind == AgentPlugKind.Context)
            || !TrayEnvironmentReady || _annotationEditor != null || _tools.Active) return false;

        // A click can arrive after a camera frame was staged but before it was presented.
        _visualFrames.Flush();
        if (ProjectAgentPlugPointer(pointer) is not { } target
            || PickContextHeader(target.Pass, target.Pointer) is not { Header: AgentContextHeader.Search } hit
            || _agentCardController.ActiveTray(hit.Key) is not { } slot) return false;

        CancelInertia();
        CancelSmoothZoom();
        CloseWindowPeek();
        ResetPeekHover();
        ClearAgentPlugHover();
        ClearAgentContextHover();
        _trayDrops.Clear();
        _trayDrops.ClearLastClick();
        RememberContextPress(pass, e);
        _agentContextOpeningPass = target.Pass;
        _agentContextSession = new(hit.Key.CardId, slot.Owner.DesktopId, slot.Slot,
            ContextDefaultCenter(hit.Layout, target.Pointer.View, slot.Owner.Bounds),
            ProjectContextGesture, CompleteContextPanelAction);
        RefreshToolPreview();
        return true;
    }

    private void RememberContextPress(OverviewOverlay pass, MouseEventArgs e)
    {
        _agentContextClick = (pass, e.Location, e.Button);
        _agentContextConsumedButtons |= e.Button;
    }

    private bool IsRepeatedAgentContextClick(OverviewOverlay pass, MouseEventArgs e)
    {
        if (e.Clicks < 2 || _agentContextClick is not { } click || click.Pass != pass || click.Button != e.Button)
            return false;
        var size = SystemInformation.DoubleClickSize;
        return Math.Abs(e.X - click.Point.X) <= size.Width && Math.Abs(e.Y - click.Point.Y) <= size.Height;
    }

    private bool RouteAgentContextMove(OverviewOverlay pass, CanvasPointer pointer)
    {
        if (_agentContextSession is not { } session) return false;
        if (ValidateAgentContext())
        {
            var previous = session.Center;
            _tools.MoveTool(pointer);
            pass.Cursor = session.IsDraggingCenter || ProjectContextGesture(pointer) is { OnHandle: true, PanelHit: AgentContextPanelHit.None }
                ? Cursors.SizeAll : Cursors.Default;
            if (session.Center != previous) _visualFrames.Request();
        }
        return true;
    }

    private bool RouteAgentContextUp(CanvasPointer pointer, MouseButtons button)
    {
        bool consumedPress = (_agentContextConsumedButtons & button) != 0;
        _agentContextConsumedButtons &= ~button;
        if (_agentContextSession == null) return consumedPress;
        if (ValidateAgentContext())
        {
            try { _tools.CompleteTool(pointer); }
            finally
            {
                ApplyPointerCapture();
                RefreshToolPreview();
            }
        }
        return true;
    }

    private bool RouteAgentContextKey(KeyEventArgs e, bool release, bool isEnterRepeat = false)
    {
        if (release)
        {
            if (!_agentContextConsumedKeys.Remove(e.KeyCode) && _agentContextSession == null) return false;
        }
        else if (_agentContextSession is { } session)
        {
            bool firstPress = _agentContextConsumedKeys.Add(e.KeyCode);
            if (ValidateAgentContext())
            {
                switch (e.KeyCode)
                {
                    case Keys.Enter when firstPress && !isEnterRepeat: CommitAgentContext(); break;
                    case Keys.Escape: CloseAgentContext(); break;
                    case Keys.Up: AdjustAgentContextRadius(session, 1); break;
                    case Keys.Down: AdjustAgentContextRadius(session, -1); break;
                }
            }
        }
        else if (!_agentContextConsumedKeys.Contains(e.KeyCode)) return false;

        e.Handled = e.SuppressKeyPress = true;
        return true;
    }

    private void AdjustAgentContextRadius(AgentContextRadiusSession session, double steps)
    {
        if (!session.AdjustRadius(steps)) return;
        _agentContextError = null;
        _visualFrames.Request();
    }

    private bool ValidateAgentContext()
    {
        if (_agentContextSession is not { } session) return false;
        if (ReferenceEquals(session, _committingAgentContext)) return true;
        var key = new AgentCableKey(session.OwnerCardId, AgentPlugKind.Context);
        if (AgentContextEnvironmentReady && session.DesktopId == _annotationDesktop()
            && _agentContextOpeningPass is { Visible: true, IsDisposed: false } pass && _passes.Contains(pass)
            && _agentCardController.ActiveTray(key)?.Slot == session.OriginalSlot) return true;
        CloseAgentContext();
        return false;
    }

    private bool AgentContextEnvironmentReady => !_disposed && _cfg.InputEnabled && CurrentMode == OverviewMode.Zooming
        && !DesktopHandoffPending && !BackgroundEditorVisible && !IsStartupIntroActive && !GuidedTutorialActive
        && !_windowInteraction.Active && !HasOtherBlockingModalOrDropdownUi && !CanvasEditorInputSuspended
        && _annotationTool?.Mode is AnnotationMode.Navigate or AnnotationMode.Select
        && !_zoneTool.Gesture.Armed && _backgroundTool?.SelectedId == null;

    private bool CloseAgentContext()
    {
        if (_agentContextSession is not { } session) return false;
        _agentContextSession = null;
        _agentContextOpeningPass = null;
        _agentContextError = null;
        if (_tools.OwnsTool(session))
        {
            _tools.Cancel();
            ApplyPointerCapture();
        }
        foreach (var pass in _passes)
            if (!pass.IsDisposed) pass.Cursor = Cursors.Default;
        if (!_disposed) _visualFrames.Request();
        return true;
    }

    private void CheckAgentContextFocusAfterDeactivation(OverviewOverlay pass)
    {
        var session = _agentContextSession;
        if ((session == null && _agentContextConsumedKeys.Count == 0) || !pass.IsHandleCreated) return;
        // Activation of a different canvas pass follows Deactivate in the same native sequence.
        pass.BeginInvoke((Action)(() =>
        {
            if (!ReferenceEquals(session, _agentContextSession) || _passes.Any(p => p.ContainsFocus)) return;
            OnAgentContextFocusLost();
        }));
    }

    private void OnAgentContextFocusLost()
    {
        _agentContextConsumedKeys.Clear();
        CloseAgentContext();
    }

    private void CompleteContextPanelAction(AgentContextPanelHit action)
    {
        if (action == AgentContextPanelHit.Cancel) CloseAgentContext();
        else CommitAgentContext();
    }

    private void CommitAgentContext()
    {
        if (_committingAgentContext != null || !ValidateAgentContext() || _agentContextSession is not { } session) return;
        var key = new AgentCableKey(session.OwnerCardId, AgentPlugKind.Context);
        _committingAgentContext = session;
        try
        {
            var snapshot = CaptureAgentContext(session);
            _agentCardController.TryCommitFrozenContext(key, session.OriginalSlot, snapshot);
            CloseAgentContext();
        }
        catch (ArgumentException ex)
        {
            _agentContextError = ex.Message;
            _visualFrames.Request();
        }
        catch (InvalidDataException)
        {
            _agentContextError = "Annotations exceed 16 MiB. Try a smaller radius.";
            _visualFrames.Request();
        }
        finally { _committingAgentContext = null; }
    }

    private AgentContextSnapshot CaptureAgentContext(AgentContextRadiusSession session)
    {
        var annotations = _annotationDocument!;
        var noteAndLinkSources = annotations.Items
            .Select(item => new AgentContextAnnotationSource(item, annotations.IsHiddenByPlugDocking(item))).ToArray();
        var workspace = _placeholderWorkspace?.Document;
        var places = workspace?.Items.Select(item => new AgentContextPlaceholderSource(item.Id, item.DesktopId,
            item.Title, item.Name, item.WebResource?.Url, item.Target, item.ExecutablePath, ContextBounds(item.Bounds),
            item.Bounds.InInventory, item.Bounds.PinnedToScreen)).ToArray() ?? [];
        var areas = CaptureAgentContextZones(session.DesktopId, workspace?.Zones ?? []);
        return AgentContextExtractor.Capture(session.DesktopId, DateTimeOffset.UtcNow, session.Center, session.Radius,
            noteAndLinkSources, places, areas);
    }

    internal static AgentContextZoneSource[] CaptureAgentContextZones(Guid desktopId, IReadOnlyList<WorkspaceZone> workspaceZones)
    {
        var zones = workspaceZones.Where(zone => zone.DesktopId == desktopId).ToArray();
        if (zones.Select(zone => zone.Id).Distinct().Count() != zones.Length)
            throw new ArgumentException("Frozen context contains duplicate zone IDs.");
        // Resolve immediate parents before the extractor filters inventory and radius.
        var hierarchy = new ZoneHierarchy(zones);
        return zones.Select(zone => new AgentContextZoneSource(zone.DesktopId,
            new AgentContextZone(zone.Id, zone.Name, zone.IsTemporaryArea ? AgentContextZoneKind.Temporary
                : zone.IsMission ? AgentContextZoneKind.Mission : AgentContextZoneKind.Project,
                new(ContextBounds(zone.Bounds)), hierarchy.Parent(zone.Id), zone.ItemIds.ToImmutableArray()),
            zone.InInventory)).ToArray();
    }

    private static CanvasRect ContextBounds(WorldRect bounds) => new(bounds.X, bounds.Y, bounds.W, bounds.H);
}
