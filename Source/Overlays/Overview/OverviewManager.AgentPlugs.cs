using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private Dictionary<Guid, bool> _visiblePlugTargets = new();
    private readonly Dictionary<Guid, AgentPlugAnimationState> _plugTransitions = new();
    private (OverviewOverlay Pass, AgentPlugChromeHit Hit, CanvasPointer Pointer)? _agentPlugHover;
    private readonly Func<bool> _isSpaceHeld;
    private readonly AgentPlugCanvasTool _agentPlugTool;
    private readonly Dictionary<AgentCableKey, AgentCableTrack> _cableTracks = new();
    private readonly Dictionary<AgentCableKey, AgentCableRetraction> _cableRetractions = new();
    private AgentCableKey? _deployingCable;
    private IReadOnlyList<AgentCablePose> _cablePoses = [];
    private IReadOnlyDictionary<Guid, CanvasRect> _visualAgentCardBounds = new Dictionary<Guid, CanvasRect>();
    private bool _hasAnimatedCables;
    private SkillLibraryService? _skillLibrary;
    private AgentSkillsPickerWindow? _skillsPicker;

    internal SkillLibraryService? SkillLibrary
    {
        get => _skillLibrary;
        set => _skillLibrary = value;
    }

    internal AgentSkillsPickerWindow? SkillsPicker => _skillsPicker;

    internal SkillLibraryService EnsureSkillLibrary()
    {
        if (_skillLibrary != null) return _skillLibrary;
        _skillLibrary = new SkillLibraryService(_appConfig.SkillLibraryPath);
        _skillLibrary.Changed += () =>
        {
            if (_disposed) return;
            _agentRuntimeDispatcher.BeginInvoke(() =>
            {
                if (!_disposed) _visualFrames.Request();
            });
        };
        _ = InitializeSkillLibraryAsync(_skillLibrary, _appConfig.AutoImportExternalSkills);
        return _skillLibrary;
    }

    private static async System.Threading.Tasks.Task InitializeSkillLibraryAsync(
        SkillLibraryService library,
        bool autoImport)
    {
        try
        {
            await library.SeedBundledSkillsAsync().ConfigureAwait(false);
            await library.RefreshAsync(runImport: autoImport).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }
        catch
        {
        }
    }

    internal ResolvedCardSkills? ResolveCardSkills(CanvasAnnotation card)
    {
        if (_disposed) return null;
        var zones = _placeholderWorkspace?.Document.Zones;
        if (zones == null) return null;
        return SkillInheritanceResolver.Resolve(card, zones, EnsureSkillLibrary());
    }

    internal void OpenSkillsPicker(AgentCableKey key, Point anchorScreenPx, System.Drawing.Rectangle workingArea,
        double? dpiScale = null)
    {
        if (_disposed || _annotationDocument == null || key.Kind != AgentPlugKind.Skills) return;
        var card = ResolveRuntimeCard(key.CardId, _annotationDesktop());
        if (card == null) return;

        var library = EnsureSkillLibrary();
        if (_skillsPicker == null)
        {
            _skillsPicker = new AgentSkillsPickerWindow(library)
            {
                ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar,
                ResolveSkills = cardId => ResolveRuntimeCard(cardId, _annotationDesktop()) is { } current
                    ? ResolveCardSkills(current) : null
            };
            _skillsPicker.SelectionChanged += (cardId, selectedIds, ignoreProject, ignoreTeam) =>
            {
                if (_disposed) return;
                _agentCardController.TryUpdateSkillsSlot(cardId, selectedIds, ignoreProject, ignoreTeam);
                _visualFrames.Request();
            };
            _skillsPicker.CloseRequested += CloseSkillsPicker;
        }

        _skillsPicker.SetCanvasOwner(CanvasPanelOwner);
        var slot = card.AgentPlugs?.Slots?.FirstOrDefault(s => s.Kind == AgentPlugKind.Skills);
        _skillsPicker.Bind(card.Id, slot);
        _skillsPicker.PositionNear(anchorScreenPx, workingArea, dpiScale, dpiScale);
        if (!_skillsPicker.IsVisible) _skillsPicker.Show();
        _skillsPicker.PositionNear(anchorScreenPx, workingArea, dpiScale, dpiScale);
        _skillsPicker.Activate();
        _layerCoordinator.RaiseAbove(CanvasLayerTier.AgentTerminal);
    }

    internal void CloseSkillsPicker()
    {
        if (_skillsPicker is { IsVisible: true } picker)
        {
            picker.Hide();
            _visualFrames.Request();
        }
    }

    private bool ReduceOverviewMotion =>
        _appConfig.ReduceStartupMotion || _appConfig.LowQualityMode || _prefersReducedStartupMotion();

    private static bool ReadSpaceNavigationKey() => (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_SPACE) & 0x8000) != 0;

    private bool CanUseAgentPlugChrome => InteractionToolReady && CanKeepAgentPlugDrag;

    private bool CanKeepAgentPlugDrag => !_disposed && _cfg.InputEnabled && CurrentMode == OverviewMode.Zooming
        && !CanvasInputSuspended && !CameraActivityInProgress && !GuidedTutorialActive && !IsStartupIntroActive
        && !_windowInteraction.Active && !PeekWorking && !HasBlockingModalOrDropdownUi
        && _annotationTool?.Mode is AnnotationMode.Select or AnnotationMode.Navigate
        && _backgroundTool?.SelectedId == null && !_zoneTool.Gesture.Armed && !_isSpaceHeld();

    private void SyncAgentPlugTargets(bool reduceMotion, long now, bool retarget = false)
    {
        if (_disposed || CurrentMode != OverviewMode.Zooming || IsStartupIntroActive || DesktopHandoffPending)
        {
            ResetAgentPlugs();
            return;
        }
        if (_missionCards == null) return;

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
            var bounds = VisualAgentCardBounds(card);
            if (!views.Any(view => AgentPlugCardVisible(view, bounds, sample)
                || HasVisibleDeployment(view, card, bounds))) continue;
            nextTargets.Add(card.Id, expanded);
            if (!retarget || !known || previous == expanded) continue;

            if (_agentPlugHover?.Hit.CardId == card.Id) _agentPlugHover = null;
            if (!animate) continue;
            if (!_plugTransitions.TryGetValue(card.Id, out var transition))
                _plugTransitions.Add(card.Id, transition = new(previous));
            transition.Retarget(expanded, now, animate: true);
        }

        foreach (var id in _plugTransitions.Keys.ToArray())
            if (!nextTargets.ContainsKey(id))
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

    private static bool AgentPlugCardVisible(CanvasViewTransform view, CanvasRect bounds, AgentPlugAnimationSample sample)
    {
        var layout = AgentCardLayout.FromDip(view.WorldToDip(bounds));
        return layout.PlugGearRect is { } gear
            && layout.PlugVisualBounds(gear, sample).IntersectsWith(AgentPlugViewport(view));
    }

    private static Rect AgentPlugViewport(CanvasViewTransform view) =>
        new(0, 0, view.Monitor.Width / view.DpiX, view.Monitor.Height / view.DpiY);

    private bool HasVisibleDeployment(CanvasViewTransform view, MissionAgentCard card, CanvasRect bounds)
    {
        if (card.Layout.AgentPlugs?.Slots is not { } slots || !AgentCableRenderer.MeetsLod(view, bounds))
            return false;
        foreach (var slot in slots)
        {
            if (!slot.Deployed || DeploymentAnchor(bounds, slot) is not { } anchor) continue;
            var hull = new Rect(AgentCableRenderer.Project(view, AgentCardLayout.SocketWorldAnchor(bounds, slot.Kind)),
                AgentCableRenderer.Project(view, anchor));
            // The maximum control point displacement includes sag and the bounded spring error.
            hull.Inflate((96 + 56) * 4 / 3.0 * view.Zoom / view.DpiX + 17,
                (96 + 56) * 4 / 3.0 * view.Zoom / view.DpiY + 17);
            var safeAnchor = AgentPlugNodeLayout.ClearOwner(anchor, anchor, bounds, slot.Kind, view);
            hull.Union(new AgentPlugNodeLayout(AgentCableRenderer.Project(view, safeAnchor), view.Zoom).PaintBounds);
            if (hull.IntersectsWith(AgentPlugViewport(view))) return true;
        }
        return false;
    }

    private AgentPlugAnimationSample SampleAgentPlugs(MissionAgentCard card, long now) =>
        _plugTransitions.TryGetValue(card.Id, out var transition)
            ? transition.Sample(now)
            : AgentPlugAnimationSample.Settled(card.Layout.AgentPlugs?.Expanded == true);

    private bool HasAnimatedAgentPlugs() => _plugTransitions.Count != 0 || _hasAnimatedCables;

    private void AdvanceAgentPlugTransitions(long timestamp)
    {
        if (_plugTransitions.Count == 0) return;
        if (CameraActivityInProgress)
        {
            _plugTransitions.Clear();
            return;
        }
        foreach (var id in _plugTransitions.Keys.ToArray())
            if (!_plugTransitions[id].IsAnimating(timestamp)) _plugTransitions.Remove(id);
    }

    private AgentPlugChromeHit? HitAgentPlugChrome(CanvasPointer pointer, long now) =>
        CanUseAgentPlugChrome && pointer.Modifiers == CanvasModifiers.None
            ? _agentCardController.HitPlugChrome(pointer, now, SampleAgentPlugs)
            : null;

    private AgentPlugDragSource? ProbeAgentPlugDrag(CanvasPointer pointer)
    {
        if (_tools.Active) return null;
        long now = _gestureClock.TickCount64;
        if (HitAgentPlugChrome(pointer, now) is { Socket: { } kind } hit)
        {
            if (_plugTransitions.TryGetValue(hit.CardId, out var transition) && transition.IsSocketAnimating(kind, now))
                return null;
            return _agentCardController.GetPlugDragSource(hit.CardId, kind);
        }
        return HitAgentPlugHandle(pointer);
    }

    private AgentPlugDragSource? HitAgentPlugHandle(CanvasPointer pointer)
    {
        if (_cablePoses.Count == 0 || !TrayEnvironmentReady || !CanUseAgentPlugChrome || pointer.Modifiers != CanvasModifiers.None
            || ProjectAgentPlugPointer(pointer) is not { } projected) return null;
        var (pass, destination) = projected;
        var point = AgentTrayDropSession.TrayPointerDip(destination);
        var viewport = TrayViewport(pass, destination.View);
        if (!viewport.Contains(point)) return null;
        for (int i = _cablePoses.Count - 1; i >= 0; i--)
        {
            var pose = _cablePoses[i];
            if (!AgentPlugNodeLayout.TryProject(pose, destination.View, viewport, out var layout)
                || !layout.Node.Contains(point)) continue;
            if (!layout.Grip.Contains(point) || pose.Trim < 1 || _cableRetractions.ContainsKey(pose.Key)
                || _agentCardController.GetPlugDragSource(pose.Key.CardId, pose.Key.Kind) is not { Slot.Deployed: true } source)
                return null;
            if (_agentCardController.HitPlugTarget(destination, _gestureClock.TickCount64, SampleAgentPlugs,
                VisualAgentCardBounds) != default) return null;
            var origin = AgentPlugNodeLayout.ToWorld(destination.View, layout.Anchor);
            var offset = new CanvasPoint(destination.World.X - origin.X, destination.World.Y - origin.Y);
            return source with { TrayGrab = new(origin, offset) };
        }
        return null;
    }

    private bool IsCurrentAgentPlugDragSource(AgentPlugDragSource source) =>
        _agentCardController.GetPlugDragSource(source.CardId, source.Kind) == (source with { TrayGrab = null });

    private void ClickAgentPlug(AgentPlugDragSource source, CanvasPointer pointer)
    {
        if (source.Slot is { Deployed: true } || !IsCurrentAgentPlugDragSource(source)
            || ProjectAgentPlugPointer(pointer) is not { } projected
            || HitAgentPlugChrome(projected.Pointer, _gestureClock.TickCount64) != new AgentPlugChromeHit(source.CardId, source.Kind))
            return;
        var origin = AgentPlugNodeLayout.AdjacentOrigin(source.Bounds, source.Kind, projected.Pointer.View);
        CommitAgentPlugDrop(new(source, origin), new(AgentPlugDropKind.Canvas, origin));
    }

    private AgentPlugDrop ClassifyAgentPlugDrop(AgentPlugDragSource source, CanvasPointer pointer)
    {
        if (!CanUseAgentPlugChrome || !IsCurrentAgentPlugDragSource(source))
            return default;
        if (ProjectAgentPlugPointer(pointer) is not { } projected) return default;
        var destination = projected.Pointer;
        var (chrome, body) = _agentCardController.HitPlugTarget(destination, _gestureClock.TickCount64, SampleAgentPlugs);
        if ((chrome?.CardId ?? body) is { } targetCardId)
        {
            if (targetCardId != source.CardId) return default;
            if (source.TrayGrab == null)
                return chrome == null || chrome.Value.Socket == source.Kind ? new(AgentPlugDropKind.Return, destination.World) : default;
        }
        var origin = source.TrayOriginAt(destination.World);
        var safeOrigin = AgentPlugNodeLayout.ClearOwner(origin, source.TrayGrab?.Origin ?? origin,
            source.Bounds, source.Kind, destination.View);
        return new(AgentPlugDropKind.Canvas, safeOrigin);
    }

    private (OverviewOverlay Pass, CanvasPointer Pointer)? ProjectAgentPlugPointer(CanvasPointer pointer)
    {
        var screen = new CanvasPoint(pointer.View.Monitor.X + pointer.Position.X,
            pointer.View.Monitor.Y + pointer.Position.Y);
        for (int i = 0; i < _passes.Count; i++)
        {
            var pass = _passes[i];
            var bounds = pass.Screen.Bounds;
            if (!pass.Visible || screen.X < bounds.Left || screen.X >= bounds.Right
                || screen.Y < bounds.Top || screen.Y >= bounds.Bottom) continue;
            if (pass.IsOutsideTaskbarRegion((int)screen.X, (int)screen.Y)) return default;
            var local = new CanvasPoint(screen.X - bounds.X, screen.Y - bounds.Y);
            var destination = pointer with { SurfaceId = i, Position = local, View = AgentPlugView(pass, SceneCamera) };
            return (pass, destination);
        }
        return default;
    }

    private void CommitAgentPlugDrop(AgentPlugDragPreview drag, AgentPlugDrop drop)
    {
        var source = drag.Source with { TrayGrab = null };
        var key = new AgentCableKey(source.CardId, source.Kind);
        if (drop.Kind == AgentPlugDropKind.Canvas)
        {
            _deployingCable = key;
            try { _agentCardController.TrySetPlugDeployment(source, drop.World); }
            finally { _deployingCable = null; }
            return;
        }

        if (source.Slot is not { Deployed: true }) return;
        long now = _gestureClock.TickCount64;
        if (CanAnimateAgentCables && AgentCardController.IsValidPlugAnchor(drop.World))
        {
            var track = GetCableTrack(key);
            var preview = track.Sample(key, source.Bounds, drop.World, 1, showNode: false, animate: true, now);
            // Changed publishes synchronously. The first frame after the return already needs this pose.
            if (preview.VisibleLength > 0) _cableRetractions[key] = new(preview, now);
        }
        if (!_agentCardController.TrySetPlugDeployment(source, null)) _cableRetractions.Remove(key);
    }

    private bool OwnsAgentPlugDrag => _tools.OwnsTool(_agentPlugTool);

    private void CancelAgentPlugDrag(OverviewOverlay? owner = null)
    {
        if (!OwnsAgentPlugDrag || (owner != null && !_tools.OwnsSurface(_passes.IndexOf(owner)))) return;
        _tools.Cancel();
        ApplyPointerCapture();
    }

    private void ValidateAgentPlugDrag()
    {
        if (_agentPlugTool.Source is { } source && (!CanKeepAgentPlugDrag
            || !IsCurrentAgentPlugDragSource(source)))
            CancelAgentPlugDrag();
    }

    private bool CanAnimateAgentCables => !ReduceOverviewMotion && !CameraActivityInProgress;

    private CanvasRect VisualAgentCardBounds(MissionAgentCard card) =>
        _visualAgentCardBounds.TryGetValue(card.Id, out var bounds) ? bounds : card.Bounds;

    private static CanvasPoint? DeploymentAnchor(CanvasRect bounds, AgentPlugSlotState slot)
    {
        var point = new CanvasPoint(bounds.X + slot.RelativeOffset.X, bounds.Y + slot.RelativeOffset.Y);
        return AgentCardController.IsValidPlugAnchor(point) ? point : null;
    }

    private AgentCableTrack GetCableTrack(AgentCableKey key)
    {
        if (!_cableTracks.TryGetValue(key, out var track)) _cableTracks.Add(key, track = new());
        return track;
    }

    private void UpdateAgentCablePoses(long now)
    {
        if (_missionCards == null || CurrentMode != OverviewMode.Zooming || IsStartupIntroActive || DesktopHandoffPending)
            return;

        bool animate = CanAnimateAgentCables;
        var views = _passes.Where(pass => pass.Visible).Select(pass => AgentPlugView(pass, SceneCamera)).ToArray();
        var next = new List<AgentCablePose>();
        var activeTracks = new HashSet<AgentCableKey>();
        var liveRetractions = new HashSet<AgentCableKey>();
        var drag = _agentPlugTool.Preview;
        var previous = _cablePoses.ToDictionary(pose => pose.Key);
        foreach (var card in MissionCards())
        {
            var bounds = VisualAgentCardBounds(card);
            var sample = SampleAgentPlugs(card, now);
            bool compact = AgentCardLayout.IsCompact(card.Bounds);
            var slots = card.Layout.AgentPlugs?.Slots ?? [];
            foreach (var socket in AgentCardLayout.PlugSockets)
            {
                var key = new AgentCableKey(card.Id, socket.Kind);
                var slot = slots.FirstOrDefault(slot => slot.Kind == socket.Kind);
                bool dragging = drag is { } preview && preview.Source.CardId == card.Id && preview.Source.Kind == socket.Kind;
                if (!animate) _cableRetractions.Remove(key);
                if (compact)
                {
                    if (animate && !_cableRetractions.ContainsKey(key) && slot is { Deployed: true }
                        && previous.TryGetValue(key, out var last) && last.ShowNode)
                        _cableRetractions.Add(key, new(last, now, new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2)));
                    AddRetraction(key, views, now, next, liveRetractions);
                    continue;
                }

                if (dragging || slot is { Deployed: true })
                    _cableRetractions.Remove(key);
                else
                {
                    AddRetraction(key, views, now, next, liveRetractions);
                    continue;
                }
                double progress = sample.Socket(key.Kind);
                if (progress <= 0 || !_visiblePlugTargets.ContainsKey(card.Id) && !dragging) continue;
                var target = dragging ? drag!.Value.World : DeploymentAnchor(bounds, slot!);
                if (target is not { } end || !AgentCardController.IsValidPlugAnchor(end)) continue;
                bool trimming = _plugTransitions.TryGetValue(card.Id, out var transition) && transition.IsSocketAnimating(key.Kind, now);
                var grab = dragging ? drag!.Value.Source.TrayGrab : null;
                var pose = GetCableTrack(key).Sample(key, bounds, end, progress, !dragging || grab != null, animate, now, trimming,
                    deploying: _deployingCable == key);
                if (grab is { } trayGrab) pose = pose with { PlacementReference = trayGrab.Origin };
                if (!CableVisible(pose, views)) continue;
                activeTracks.Add(key);
                next.Add(pose);
            }
        }
        foreach (var key in _cableTracks.Keys.ToArray())
            if (!activeTracks.Contains(key)) _cableTracks.Remove(key);
        foreach (var key in _cableRetractions.Keys.ToArray())
            if (!liveRetractions.Contains(key)) _cableRetractions.Remove(key);
        _cablePoses = next;
        _hasAnimatedCables = next.Any(pose => pose.Animated);
    }

    private void AddRetraction(AgentCableKey key, CanvasViewTransform[] views, long now,
        List<AgentCablePose> poses, HashSet<AgentCableKey> live)
    {
        if (!_cableRetractions.TryGetValue(key, out var retraction)
            || retraction.Sample(now) is not { } pose || !CableVisible(pose, views)) return;
        live.Add(key);
        poses.Add(pose);
    }

    private static bool CableVisible(AgentCablePose pose, CanvasViewTransform[] views) =>
        (pose.VisibleLength > 0 || pose.ShowNode) && views.Any(view => AgentCableRenderer.MeetsLod(view, pose.CardBounds)
            && AgentCableRenderer.ControlBounds(pose, view).IntersectsWith(AgentPlugViewport(view)));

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
        CloseSkillsPicker();
        CloseAgentContext();
        CancelAgentPlugDrag();
        _trayDrops.Clear();
        _trayDrops.ClearLastClick();
        _agentPlugHover = null;
        _agentContextHover = null;
        _plugTransitions.Clear();
        _visiblePlugTargets.Clear();
        _cableTracks.Clear();
        _cableRetractions.Clear();
        _cablePoses = [];
        _visualAgentCardBounds = new Dictionary<Guid, CanvasRect>();
        _hasAnimatedCables = false;
    }
}

internal sealed class AgentCableTrack
{
    private readonly AgentCablePhysics _physics = new();
    private AgentCablePath? _path;
    private long? _pulseStart;
    private long _lastActivity;
    private long _lastSample;
    private double _lastProgress;
    private bool _lastShowNode;

    public AgentCablePose Sample(AgentCableKey key, CanvasRect bounds, CanvasPoint end, double progress,
        bool showNode, bool animate, long now, bool trimming = false, bool deploying = false)
    {
        var start = AgentCardLayout.SocketWorldAnchor(bounds, key.Kind);
        bool moved = _path != null && (_path.Curve.Start != start || _path.Curve.End != end);
        bool active = deploying || (_path == null
            ? !showNode || trimming
            : moved || progress != _lastProgress || showNode != _lastShowNode);
        if (!animate)
        {
            _pulseStart = null;
            _physics.Reset(start, end, now);
        }
        else
        {
            if (active)
            {
                if (_pulseStart == null || now - _lastActivity >= 600) _pulseStart = now;
                _lastActivity = now;
            }
            else if (now - _lastActivity >= 600) _pulseStart = null;

            if (_path == null) _physics.Reset(start, end, now);
            else
            {
                // A settled cable may have been idle for minutes before these endpoints moved.
                if (moved && _physics.IsSettled && now - _lastSample > 67)
                    _physics.Reset(_path.Curve.Start, _path.Curve.End, now);
                _physics.Advance(start, end, now);
            }
        }
        _lastSample = now;
        _lastProgress = progress;
        _lastShowNode = showNode;
        if (_path == null || _path.Curve != _physics.CurrentCurve) _path = new(_physics.CurrentCurve);
        var pulse = _path.Length > 0 ? _pulseStart : null;
        return new(key, bounds, _path, Math.Clamp(progress, 0, 1), progress, 1, showNode,
            animate && (!_physics.IsSettled || pulse != null || trimming), pulse);
    }
}

internal sealed record AgentCableRetraction(AgentCablePose Initial, long Started, CanvasPoint? PillCenter = null)
{
    private const double ReturnDurationMs = 120;
    private const double PillDurationMs = 240;

    public AgentCablePose? Sample(long now)
    {
        double duration = PillCenter.HasValue ? PillDurationMs : ReturnDurationMs;
        double t = Math.Clamp((now - Started) / duration, 0, 1);
        if (t >= 1) return null;
        double progress = t * t * (3 - 2 * t);
        return Initial with
        {
            Path = PillCenter is { } center ? MoveSourceToPill(center, progress) : Initial.Path,
            Trim = Initial.Trim * (1 - progress),
            SocketCorrection = Initial.SocketCorrection * (PillCenter.HasValue ? 1 - progress : 1),
            Animated = true,
            PulseStart = Initial.PulseStart ?? Started
        };
    }

    private AgentCablePath MoveSourceToPill(CanvasPoint center, double progress)
    {
        if (progress == 0) return Initial.Path;
        var curve = Initial.Path.Curve;
        double dx = (center.X - curve.Start.X) * progress, dy = (center.Y - curve.Start.Y) * progress;
        CanvasPoint Shift(CanvasPoint point, double scale) => new(point.X + scale * dx, point.Y + scale * dy);
        return new(new(Shift(curve.Start, 1), Shift(curve.Control1, 2.0 / 3), Shift(curve.Control2, 1.0 / 3), curve.End));
    }
}
