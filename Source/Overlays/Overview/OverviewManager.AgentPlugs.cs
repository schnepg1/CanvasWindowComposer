using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

internal sealed partial class OverviewManager
{
    private Dictionary<Guid, bool> _visiblePlugTargets = new();
    private readonly Dictionary<Guid, AgentPlugAnimationState> _plugTransitions = new();
    private (OverviewOverlay Pass, AgentPlugChromeHit Hit, CanvasPointer Pointer)? _agentPlugHover;
    private readonly Func<bool> _isSpaceHeld;

    private bool ReduceOverviewMotion =>
        _appConfig.ReduceStartupMotion || _appConfig.LowQualityMode || _prefersReducedStartupMotion();

    private static bool ReadSpaceNavigationKey() => (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_SPACE) & 0x8000) != 0;

    private bool CanUseAgentPlugChrome => !_disposed && _cfg.InputEnabled && CurrentMode == OverviewMode.Zooming
        && InteractionToolReady && !CanvasInputSuspended && !CameraActivityInProgress
        && !_windowInteraction.Active && !PeekWorking && !HasBlockingModalOrDropdownUi
        && _annotationTool?.Mode is AnnotationMode.Select or AnnotationMode.Navigate
        && _backgroundTool?.SelectedId == null && !_zoneTool.Gesture.Armed && !_isSpaceHeld();

    private void SyncAgentPlugTargets(bool reduceMotion, bool retarget = false)
    {
        if (_disposed || CurrentMode != OverviewMode.Zooming || IsStartupIntroActive || DesktopHandoffPending)
        {
            ResetAgentPlugs();
            return;
        }
        if (_missionCards == null) return;

        long now = _gestureClock.TickCount64;
        bool animate = !reduceMotion && !CameraActivityInProgress;
        if (!animate) _plugTransitions.Clear();

        var camera = SceneCamera;
        var views = _passes.Where(pass => pass.Visible).Select(pass => AgentPlugView(pass, camera)).ToArray();
        var nextTargets = new Dictionary<Guid, bool>();
        foreach (var card in MissionCards())
        {
            if (AgentCardLayout.IsCompact(card.Bounds)) continue;
            bool expanded = card.Layout.AgentPlugs?.Expanded == true;
            bool known = _visiblePlugTargets.TryGetValue(card.Id, out bool previous);
            var sample = _plugTransitions.TryGetValue(card.Id, out var active)
                ? active.Sample(now)
                : AgentPlugAnimationSample.Settled(retarget && animate && known ? previous : expanded);
            if (!views.Any(view => AgentPlugCardVisible(view, card, sample))) continue;
            nextTargets.Add(card.Id, expanded);
            if (!retarget || !known || previous == expanded) continue;

            if (_agentPlugHover?.Hit.CardId == card.Id) _agentPlugHover = null;
            if (!animate) continue;
            if (!_plugTransitions.TryGetValue(card.Id, out var transition))
                _plugTransitions.Add(card.Id, transition = new(previous));
            transition.Retarget(expanded, now, animate: true);
        }

        foreach (var id in _plugTransitions.Keys.ToArray())
            if (!nextTargets.ContainsKey(id) || !_plugTransitions[id].IsAnimating(now))
                _plugTransitions.Remove(id);
        _visiblePlugTargets = nextTargets;

        if (_agentPlugHover is { } hover && (!CanUseAgentPlugChrome
            || !nextTargets.ContainsKey(hover.Hit.CardId)
            || _agentCardController.HitPlugChrome(hover.Pointer with { View = AgentPlugView(hover.Pass, camera) },
                now, SampleAgentPlugs) != hover.Hit))
            _agentPlugHover = null;
    }

    private static CanvasViewTransform AgentPlugView(OverviewOverlay pass, CanvasCamera camera)
    {
        var bounds = pass.Screen.Bounds;
        double dpi = pass.MonitorDpi / 96.0;
        return new(camera.X, camera.Y, camera.Zoom, new(bounds.X, bounds.Y, bounds.Width, bounds.Height), dpi, dpi);
    }

    private static bool AgentPlugCardVisible(CanvasViewTransform view, MissionAgentCard card, AgentPlugAnimationSample sample)
    {
        var layout = AgentCardLayout.FromDip(view.WorldToDip(card.Bounds));
        return layout.PlugGearRect is { } gear
            && layout.PlugVisualBounds(gear, sample).IntersectsWith(new Rect(0, 0,
                view.Monitor.Width / view.DpiX, view.Monitor.Height / view.DpiY));
    }

    private AgentPlugAnimationSample SampleAgentPlugs(MissionAgentCard card, long now) =>
        _plugTransitions.TryGetValue(card.Id, out var transition)
            ? transition.Sample(now)
            : AgentPlugAnimationSample.Settled(card.Layout.AgentPlugs?.Expanded == true);

    private bool HasAnimatedAgentPlugs()
    {
        if (_plugTransitions.Count == 0) return false;
        if (CameraActivityInProgress)
        {
            _plugTransitions.Clear();
            return false;
        }
        long now = _gestureClock.TickCount64;
        foreach (var id in _plugTransitions.Keys.ToArray())
            if (!_plugTransitions[id].IsAnimating(now)) _plugTransitions.Remove(id);
        return _plugTransitions.Count != 0;
    }

    private AgentPlugChromeHit? HitAgentPlugChrome(CanvasPointer pointer, long now) =>
        CanUseAgentPlugChrome && pointer.Modifiers == CanvasModifiers.None
            ? _agentCardController.HitPlugChrome(pointer, now, SampleAgentPlugs)
            : null;

    private bool TryToggleAgentPlugs(CanvasPointer pointer, int clicks)
    {
        if (HitAgentPlugChrome(pointer, _gestureClock.TickCount64) is not { IsGear: true } hit) return false;
        if (clicks <= 1 && MissionCards().FirstOrDefault(card => card.Id == hit.CardId) is { } current)
            _agentCardController.SetPlugsExpanded(hit.CardId, current.Layout.AgentPlugs?.Expanded != true);
        return true;
    }

    private bool ObserveAgentPlugHover(OverviewOverlay pass, CanvasPointer pointer)
    {
        long now = _gestureClock.TickCount64;
        var hit = HitAgentPlugChrome(pointer, now);
        var target = hit;
        if (hit is { IsGear: false } socket && _plugTransitions.TryGetValue(socket.CardId, out var transition)
            && transition.IsAnimating(now))
            target = null;

        if (target is { } hover)
        {
            bool changed = _agentPlugHover?.Pass != pass || _agentPlugHover?.Hit != hover;
            _agentPlugHover = (pass, hover, pointer);
            if (changed) _visualFrames.Request();
        }
        else ClearAgentPlugHover();
        return hit != null;
    }

    private void ClearAgentPlugHover(OverviewOverlay? pass = null)
    {
        if (_agentPlugHover is not { } hover || (pass != null && pass != hover.Pass)) return;
        _agentPlugHover = null;
        _visualFrames.Request();
    }

    private AgentPlugChromeHit? AgentPlugHoverForPass(OverviewOverlay pass) =>
        _agentPlugHover is { } hover && hover.Pass == pass ? hover.Hit : null;

    private void ResetAgentPlugs()
    {
        _agentPlugHover = null;
        _plugTransitions.Clear();
        _visiblePlugTargets.Clear();
    }
}
