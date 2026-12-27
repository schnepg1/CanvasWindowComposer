using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop.Overlays;

// Project-area input and annotations; native overview lifecycle stays in the coordinator.
internal sealed partial class OverviewManager
{
    private ZoneService? _zones;
    private Guid _zoneDesktop;
    private WorkspaceService? _placeholderWorkspace;
    private IReadOnlyDictionary<IntPtr, string> _placeholderTitles = new Dictionary<IntPtr, string>();
    private IntPtr _hoveredPlaceholder;
    private (OverviewOverlay Pass, Guid ZoneId)? _hoveredBeacon;

    private bool CanUseMicroBeacons => CurrentMode == OverviewMode.Zooming && _cfg.InputEnabled
        && InteractionToolReady && !CanvasInputSuspended && !HasBlockingModalOrDropdownUi
        && !_windowInteraction.Active && !PeekWorking && !_isSpaceHeld();

    private bool CanHoverMicroBeacons => CanUseMicroBeacons && !WindowNavigationActive
        && !_inertia.IsActive && !_smoothZoom.IsActive;

    private ZoneView? HitMicroBeacon(CanvasPointer pointer)
        => _zones is { } zones ? ZoneLabelLayout.HitMicroBeacon(zones.Items, pointer.View, pointer.Position) : null;

    private void UpdateBeaconHover(OverviewOverlay pass, Guid? zoneId)
    {
        (OverviewOverlay Pass, Guid ZoneId)? hover = zoneId is { } id ? (pass, id) : null;
        if (_hoveredBeacon == hover) return;
        _hoveredBeacon = hover;
        _visualFrames.Request();
    }

    private bool IsActiveWindowCard(IntPtr cardHandle, PlaceholderForm? card)
    {
        if (_cardSources.TryGetValue(cardHandle, out var source) && source != IntPtr.Zero)
        {
            return !_wm.UsesCachedPreview(source)
                && (_win32.GetWindowStyle(source) & (int)WINDOW_STYLE.WS_MINIMIZE) == 0
                && _win32.IsWindowVisible(source);
        }
        return card?.IsActiveWindow == true;
    }

    private bool IsMinimizedWindowCard(IntPtr cardHandle, PlaceholderForm? card)
    {
        if (_cardSources.TryGetValue(cardHandle, out var source) && source != IntPtr.Zero)
        {
            return (_wm.UsesCachedPreview(source)
                || (_win32.GetWindowStyle(source) & (int)WINDOW_STYLE.WS_MINIMIZE) != 0)
                && _win32.GetWindowProcessId(source) != 0;
        }
        return card?.IsMinimizedWindow == true;
    }

    public void AttachPlaceholderWorkspace(WorkspaceService workspace)
    {
        if (_placeholderWorkspace != null)
        {
            _placeholderWorkspace.Changed -= RefreshPlaceholderTitles;
            _placeholderWorkspace.Kanban.Changed -= OnKanbanChanged;
            _placeholderWorkspace.ZoneLayoutRecorded -= OnZoneLayoutRecorded;
            _placeholderWorkspace.TemporaryWindowsArrived -= OnTemporaryWindowsArrived;
            _placeholderWorkspace.AdditionalPlacementObstacles = null;
            _placeholderWorkspace.InventoryCollected -= OnInventoryCollected;
            _placeholderWorkspace.InventoryRequested -= OnInventoryRequested;
            _placeholderWorkspace.ArrivalViewportProvider = null;
        }
        _placeholderWorkspace = workspace;
        _kanbanLayer?.Invalidate();
        workspace.Kanban.Changed += OnKanbanChanged;
        if (_annotationDocument != null)
        {
            _teamPods = new(workspace, _annotationDocument);
            RefreshTeamTelemetry();
        }
        workspace.Changed += RefreshPlaceholderTitles;
        workspace.ZoneLayoutRecorded += OnZoneLayoutRecorded;
        workspace.TemporaryWindowsArrived += OnTemporaryWindowsArrived;
        AttachInventory(workspace);
        workspace.AdditionalPlacementObstacles = () => (_annotationDocument?.Items
            .Where(a => a.DesktopId == _annotationDesktop() && !a.InInventory && !HiddenByPlugDocking(a)) ?? Enumerable.Empty<CanvasAnnotation>())
            .Concat(CurrentTutorial is { Visible: true } notes ? notes.Layout.Items : Array.Empty<CanvasAnnotation>())
            .Select(a => new WorldRect { X = a.Bounds.X, Y = a.Bounds.Y, W = a.Bounds.Width, H = a.Bounds.Height }).ToArray();
        RefreshPlaceholderTitles();
    }

    private void RefreshPlaceholderTitles()
    {
        if (_disposed) return;
        RefreshInventory();
        RefreshGuidianPlaces();
        _placeholderTitles = _placeholderWorkspace?.GetPlaceholderTitles() ?? new Dictionary<IntPtr, string>();
        RefreshTemporaryDrawer();
        CleanOrphanedArrows();
        ReconcileConnectedArrows();
        // Project areas and their folders regroup the agent drawer without a Herdr round trip.
        UpdateAgentSessionCards();
        if (CurrentMode != OverviewMode.Hidden)
        {
            RefreshOverviewWindows();
            if (MotionActive) RefreshCardIdentities();
            ReconcileVisuals();
        }
    }

    private void RefreshOverviewWindows()
        => _windows.Refresh(includeScreenFixedWindows: ShouldShowScreenFixedWindowsDuringPan,
            representedWindows: _placeholderWorkspace?.GetRepresentedWindows(), preserveSelection: true,
            navigationTarget: _navigationDisplayTarget);

    private int HitOverviewWindow(OverviewOverlay pass, int x, int y, double wx, double wy)
    {
        var handle = pass.HitPlaceholderLabel(x, y);
        if (handle != IntPtr.Zero)
            for (int i = 0; i < _windows.Count; i++)
                if (_windows.Windows[i].HWnd == handle) return i;
        return _windows.HitTest(wx, wy);
    }
    public event Action? ZonePanelRequested;
    public event Action<WorldRect>? ZoneDrawn;
    public event Action<Guid, double, double>? ZoneMoveRequested;
    public event Action<Guid, WorldRect>? ZoneResizeRequested;
    public event Action<bool>? ZoneHistoryRequested;

    public void RefreshZoneLayout()
    {
        _windows.SyncGeometry();
        foreach (var entry in _windows.Windows) _thumbnails.UpdateWorldRect(entry.HWnd, entry.World);
        ReconcileConnectedArrows();
        ReconcileVisuals();
    }

    public void AttachZones(ZoneService zones)
    {
        if (_zones != null) _zones.Changed -= RefreshZoneAnnotations;
        _zones = zones;
        _zoneDesktop = zones.DesktopId;
        if (_mainDesktopId == Guid.Empty && zones.DesktopId != Guid.Empty) _mainDesktopId = zones.DesktopId;
        zones.Changed += RefreshZoneAnnotations;
    }

    public void BeginZone()
    {
        TransitionTo(OverviewMode.Zooming);
        SetCanvasTool(null);
        _zoneTool.Arm();
        RefreshZoneAnnotations();
        if (_passes.Count > 0) _passes[0].Activate();
    }

    public void JumpToZone(ZoneView zone)
    {
        CancelInteraction();
        Selection.Replace([new(CanvasItemKind.Project, zone.Id)]);
        TransitionTo(OverviewMode.Zooming);
        var fit = ZoneGeometry.Fit(zone.Bounds, _screens.PrimaryWorkingArea);
        _startupIntroLanded = false;
        NavigateToCamera(new CanvasCamera(fit.X, fit.Y, fit.Zoom), landInDesktopView: false);
    }

    private void RefreshZoneAnnotations()
    {
        if (_zones != null && _zoneDesktop != _zones.DesktopId)
        {
            _zoneDesktop = _zones.DesktopId;
            _hoveredBeacon = null;
            CancelInteraction();
        }
        _kanbanLayer?.Invalidate();
        if (CurrentMode == OverviewMode.Hidden) return;
        var camera = SceneCamera;
        var focal = GetTransitionFocalPoint(camera);
        bool simplifyDuringMotion = MotionActive && _appConfig.SimplifyWindowCardsDuringMotion;
        var inputs = new List<OverviewCardInput>();
        _cardImages.BeginFrame();
        List<PlaceholderAnnotation>? gestureCards = null;
        bool hasRestoreFallback = false;
        // Each card borrows a prefix of one detached frame array. Copying every
        // previous window per card used quadratic memory in dense overviews.
        var occluders = new WorldRect[_windows.Count];
        long gauge = _gestureClock.TickCount64;
        for (int i = 0; i < _windows.Count; i++)
        {
            var entry = _windows.Windows[i];
            bool visible = !entry.ScreenFixed && _passes.Exists(pass =>
            {
                var b = pass.Screen.Bounds;
                return (entry.World.X - camera.X) * camera.Zoom < b.Right
                    && (entry.World.X + entry.World.W - camera.X) * camera.Zoom > b.Left
                    && (entry.World.Y - camera.Y) * camera.Zoom < b.Bottom
                    && (entry.World.Y + entry.World.H - camera.Y) * camera.Zoom > b.Top;
            });
            bool priority = i == _windows.SelectedIndex || entry.HWnd == _hoveredPlaceholder
                || (_tools.Kind == CanvasInteractionKind.Window && i == _dragIndex)
                || (_tools.Kind == CanvasInteractionKind.WindowResize && i == _resizeIndex);
            bool restoreFallback = visible && _restoringGesturePreviews
                && !_placeholderTitles.ContainsKey(entry.HWnd) && !_thumbnails.HasVisibleSource(entry.HWnd);
            if (visible && (GesturePreviewsActive || restoreFallback))
            {
                // Reuse an existing immutable card image or cached native source.
                // A title card is immediate when no image exists; never capture here.
                var placeholder = Control.FromHandle(entry.HWnd) as PlaceholderForm;
                var image = placeholder?.CachedOverviewImage;
                var logo = placeholder?.OverviewLogo;
                bool cachedThumbnail = _thumbnails.HasVisibleSource(entry.HWnd)
                    || (_cardSources.TryGetValue(entry.HWnd, out var cachedSource) && _thumbnails.HasVisibleSource(cachedSource));
                if (cachedThumbnail) image = null;
                (gestureCards ??= new()).Add(new(entry.HWnd, GestureTitle(entry.HWnd), entry.World, priority,
                    image, new ArraySegment<WorldRect>(occluders, 0, i), ImageOpacity: image != null || cachedThumbnail ? 1 : 0,
                    LabelOpacity: image != null ? 0 : 1, Logo: logo,
                    LaunchStatus: placeholder?.LaunchStatus, LogoBounds: placeholder?.OverviewLogoBounds,
                    ImageIsOverlay: image != null && placeholder?.OverviewImageIsOverlay == true,
                    IsActiveWindow: IsActiveWindowCard(entry.HWnd, placeholder),
                    IsMinimizedWindow: IsMinimizedWindowCard(entry.HWnd, placeholder)));
                hasRestoreFallback |= restoreFallback;
            }
            else if (visible && _overviewItemIds.TryGetValue(entry.HWnd, out var id))
            {
                long stagger = CalculateStagger(entry.World, camera, focal);
                if (_placeholderTitles.TryGetValue(entry.HWnd, out var title)
                    && Control.FromHandle(entry.HWnd) is PlaceholderForm card)
                {
                    bool simple = _wm.OverviewUsesSimpleCards;
                    // The transition controller retains the outgoing frozen image
                    // only until the fade ends; distant cards create no new bitmap.
                    if (simple) card.ReleaseOverviewImage();
                    var image = simple ? null : card.CachedOverviewImage;
                    double projectedEdge = Math.Max(entry.World.W, entry.World.H) * camera.Zoom;
                    int dimension = OverviewCardImageQueue.ImageDimension(projectedEdge);
                    bool upgrade = image is System.Windows.Media.Imaging.BitmapSource bitmap
                        && dimension > Math.Max(bitmap.PixelWidth, bitmap.PixelHeight)
                        && projectedEdge > Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) * 1.25;
                    bool wireframeLod = PlaceholderAnnotationLayer.ShouldUseWireframeLod(simplifyDuringMotion, camera.Zoom, projectedEdge);
                    if (!simple && !wireframeLod && (image == null || upgrade))
                        _cardImages.RequestImage(id, priority ? -1 : stagger, () =>
                        {
                            if (!card.IsDisposed) card.GetOverviewImage(dimension);
                        }, dimension);
                    bool underlay = _cardSources.TryGetValue(entry.HWnd, out var source) && CanShowUnderlay(source);
                    inputs.Add(new(id, new(entry.HWnd, title, entry.World, priority,
                        image, new ArraySegment<WorldRect>(occluders, 0, i),
                        Logo: card.OverviewLogo, LaunchStatus: card.LaunchStatus,
                        LogoBounds: card.OverviewLogoBounds, ImageIsOverlay: card.OverviewImageIsOverlay,
                        PeekProgress: PeekHoverProgress(entry.HWnd, gauge),
                        IsActiveWindow: IsActiveWindowCard(entry.HWnd, card),
                        IsMinimizedWindow: IsMinimizedWindowCard(entry.HWnd, card)),
                        simple ? OverviewCardMode.Simple : OverviewCardMode.Detailed, underlay, stagger,
                        DetailReady: simple || image != null));
                }
                else
                {
                    OverviewCardImageCache.Default.Demote(id);
                    inputs.Add(new(id, new(entry.HWnd, "", entry.World, priority, Occluders: new ArraySegment<WorldRect>(occluders, 0, i),
                        PeekProgress: PeekHoverProgress(entry.HWnd, gauge),
                        IsActiveWindow: IsActiveWindowCard(entry.HWnd, null),
                        IsMinimizedWindow: IsMinimizedWindowCard(entry.HWnd, null)),
                        OverviewCardMode.Live, !_wm.UsesCachedPreview(entry.HWnd) && _thumbnails.HasLiveSource(entry.HWnd), stagger));
                }
            }
            else if (_placeholderTitles.ContainsKey(entry.HWnd) && Control.FromHandle(entry.HWnd) is PlaceholderForm offscreen)
                offscreen.ReleaseOverviewImage();
            if (entry.ScreenFixed)
            {
                var rect = _win32.GetWindowRect(entry.HWnd);
                occluders[i] = new WorldRect { X = camera.X + rect.x / camera.Zoom,
                    Y = camera.Y + rect.y / camera.Zoom, W = rect.w / camera.Zoom, H = rect.h / camera.Zoom };
            }
            else occluders[i] = entry.World;
        }
        _cardImages.EndFrame();
        IReadOnlyList<PlaceholderAnnotation> cards;
        if (GesturePreviewsActive)
        {
            _cardAnimationTimer?.Stop();
            cards = gestureCards is { } moving ? moving : Array.Empty<PlaceholderAnnotation>();
        }
        else
        {
            var normalCards = _cardTransitions.Update(inputs, Environment.TickCount64);
            cards = gestureCards == null ? normalCards : normalCards.Concat(gestureCards).ToArray();
            UpdateCardAnimationTimer();
        }
        RetryGestureRestoration(hasRestoreFallback);
        _annotationCards = cards;
        RefreshToolPreview();
        UpdateAgentSessionCards();
    }

    private IReadOnlyList<PlaceholderAnnotation> _annotationCards = Array.Empty<PlaceholderAnnotation>();

    private IReadOnlyDictionary<Guid, CanvasRect> CurrentAgentCardPreviewBounds()
    {
        var moved = new Dictionary<Guid, CanvasRect>();
        if (_selectionTool is { } selection && selection.Offset != default)
            AddCards(selection.Ghosts, selection.Offset);
        var gesture = _zoneTool.Gesture;
        if (gesture.Kind == ZoneGestureKind.Move && gesture.MovingId is { } zone && gesture.Preview != null)
            AddCards(SelectionZoneMembers(zone, SelectionItems()), new(gesture.Dx, gesture.Dy));
        // A corner drag draws the card at its preview box until the release commits it.
        if (_agentCardResizePreview is { } resizing) moved[resizing.CardId] = resizing.Bounds;
        return moved;

        void AddCards(IEnumerable<CanvasSelectionItem> members, CanvasPoint offset)
        {
            var cardIds = MissionCards().Select(card => card.Id).ToHashSet();
            foreach (var item in members)
            {
                if (item.Key.Kind != CanvasItemKind.Annotation || !cardIds.Contains(item.Key.Id)) continue;
                var bounds = item.Bounds;
                moved[item.Key.Id] = bounds with { X = bounds.X + offset.X, Y = bounds.Y + offset.Y };
            }
        }
    }

    private (Guid ZoneId, WorldRect Bounds)? CurrentDraggedBeacon(IReadOnlyList<ZoneView> zones)
    {
        if (_zoneTool.Gesture.Kind == ZoneGestureKind.Move && _zoneTool.Gesture.MovingId is { } movingId
            && _zoneTool.Gesture.Preview is { } moved)
            return (movingId, moved);

        if (_selectionTool is { Offset: var offset } sel && offset != default)
        {
            foreach (var item in sel.Ghosts)
            {
                if (item.Key.Kind != CanvasItemKind.Project) continue;
                var zone = zones.FirstOrDefault(z => z.Id == item.Key.Id);
                if (zone == null) continue;
                if (ZoneLayoutPlanner.TryTranslate(zone.Bounds, offset.X, offset.Y, out var translated, area: true))
                    return (zone.Id, translated);
            }
        }
        return null;
    }

    private void RefreshToolPreview()
    {
        if (_disposed || CurrentMode == OverviewMode.Hidden) return;
        if (_hoveredBeacon != null && !CanHoverMicroBeacons) _hoveredBeacon = null;
        bool reduceMotion = ReduceOverviewMotion;
        long timestamp = _gestureClock.TickCount64;
        ValidateAgentPlugDrag();
        bool hadCardPreview = _visualAgentCardBounds.Count != 0;
        _visualAgentCardBounds = CurrentAgentCardPreviewBounds();
        if (hadCardPreview || _visualAgentCardBounds.Count != 0) UpdateTerminalOverlaysPlacement();
        SyncAgentPlugTargets(reduceMotion, timestamp);
        AdvanceAgentPlugTransitions(timestamp);
        UpdateAgentCablePoses(timestamp);
        _trayDrops.UpdatePreview();
        RefreshDockedTrayEditor();
        ValidateAgentContext();
        if (_composerWindow is { WaitingForBrowser: true })
        {
            if (_unifiedDock?.IsAlive == true) _unifiedDock.Present(false);
            return;
        }
        var camera = SceneCamera;
        _missionWindows.Position(camera);
        bool zooming = CurrentMode == OverviewMode.Zooming;
        _selectionRenderItems=zooming && _selectionLayer!=null?SelectionItems().Where(i=>i.Key.Kind!=CanvasItemKind.Annotation || !_composerPreviewIds.Contains(i.Key.Id)).ToArray():[];
        if (_annotationTool?.Preview is {} annotationPreview)
            _selectionRenderItems=_selectionRenderItems.Select(i=>i.Key.Kind==CanvasItemKind.Annotation && i.Key.Id==annotationPreview.Id
                ?i with { Bounds=annotationPreview.Bounds }:i).ToArray();
        var zones = !zooming || _zones == null ? new List<ZoneView>() : new List<ZoneView>(_zones.Items);
        if (_zoneTool.Gesture.MovingId is { } movingId && _zoneTool.Gesture.Preview is { } moved)
        {
            var movingIds = new HashSet<Guid> { movingId };
            for (int i = 0; i < zones.Count; i++)
            {
                if (_zoneTool.Gesture.Kind == ZoneGestureKind.Move && zones[i].ParentId is { } parent && movingIds.Contains(parent))
                {
                    movingIds.Add(zones[i].Id);
                    if (ZoneLayoutPlanner.TryTranslate(zones[i].Bounds, _zoneTool.Gesture.Dx, _zoneTool.Gesture.Dy, out var child, area:true))
                        zones[i] = zones[i] with { Bounds = child };
                }
                if (zones[i].Id == movingId) zones[i] = zones[i] with { Bounds = moved };
            }
        }
        OverviewAnnotationSnapshot? frame = null;
        var contextHover = ContextHoverForFrame();
        var contextCircles = ContextCirclesForFrame(contextHover);
        var context = _agentContextSession;
        var missionCards = MissionCards().ToArray();
        var terminalOverlays = GetTerminalOverlayBounds();
        OverviewOverlay? firstPass = null;
        foreach (var p in _passes)
            if (p.Visible)
            {
                // Detach the lists once; each monitor only changes viewport data.
                frame ??= OverviewAnnotationSnapshot.Create(zones, camera.X, camera.Y, camera.Zoom, p.Screen.Bounds,
                _zoneTool.Gesture.Kind == ZoneGestureKind.Draw ? _zoneTool.Gesture.Preview : null,
                _zoneTool.Gesture.Armed || _zoneTool.Gesture.Kind == ZoneGestureKind.Draw, _zoneTool.Gesture.Ghosts, _annotationCards,
                !IsStartupIntroActive && context == null, _startupIntroFrame, p.Screen.Primary, _interactionError ?? _annotationError, reduceMotion: reduceMotion, timestamp: timestamp,
                motionActive: MotionActive, selectedZoneId: _zoneTool.SelectedZoneId)
                with { ShowZoneResizeHandles = ShowProjectResizeHandles(), FocusedAgentCard = FocusedAgentCardId(),
                    BackgroundOccluders = BackgroundOccluders(camera), WindowStats = WindowStats(),
                    VisualAgentCardBounds = _visualAgentCardBounds, AgentCables = _cablePoses,
                    DockedNotes = DockedNotesForFrame(), EditingDockedNote = _dockedTrayEdit?.Note.Id,
                    AgentContextCircles = contextCircles,
                    AgentContextDraft = context == null ? null : new(context.Center, context.Radius),
                    AgentContextMessage = _agentContextError ?? (context?.OriginalSlot.DockedTextCardId != null
                        ? "The saved radius supplements the tray note. If they conflict, the tray note takes precedence." : null),
                    SimplifyWindowCardsDuringMotion = _appConfig.SimplifyWindowCardsDuringMotion,
                    MinimizationStatus = _appConfig.EnableAutomaticMinimization
                    ? "Auto-minimize: on" : "Auto-minimize: off",
                    ShowIkigai = IsMainDesktop && !IsStartupIntroActive,
                    HudInfoHovered = _hudInfoHoverPass == p,
                    DraggedBeacon = zooming ? CurrentDraggedBeacon(zones) : null };
                var b = p.Screen.Bounds;
                p.StageAnnotations(frame with
                {
                    Screen = new(b.X, b.Y, b.Width, b.Height),
                    ShowIntroTitle = p.Screen.Primary,
                    HoveredBeaconZoneId = _hoveredBeacon?.Pass == p ? _hoveredBeacon?.ZoneId : null,
                    AgentRuntime = BuildAgentRuntimePass(p, AgentPlugView(p, camera), missionCards, terminalOverlays),
                    AgentPlugHover = AgentPlugHoverForPass(p),
                    AgentContextHover = _agentContextHover?.Pass == p ? contextHover : null,
                    AgentContextPanel = _agentContextOpeningPass == p ? ContextPanel(p, AgentPlugView(p, camera)) : null,
                    AgentTrayHighlight = _trayDrops.HighlightFor(p)
                });
                firstPass ??= p;
            }
        // Every annotation window is owned by this UI thread/Dispatcher. Prepare
        // all viewports, then service render-priority work once for the whole frame.
        UpdateAnnotationAnimationTimer();
        foreach (var p in _passes) if (p.Visible) p.PrepareAnnotations();
        // A card drag waits for the render just like camera motion does. The barrier costs a
        // round trip per pointer move, and the drag must stay under the cursor.
        if (!MotionActive && !IsAgentCardResizeActive) firstPass?.FlushAnnotations();
        RefreshAnnotationUi();
        RefreshTourUi();
    }

    private bool HandleZoneKey(OverviewOverlay pass, KeyEventArgs e)
    {
        if (_zones != null && e.Control && !e.Alt && (e.KeyCode == Keys.Z || e.KeyCode == Keys.Y))
        {
            CancelInteraction();
            ZoneHistoryRequested?.Invoke(e.KeyCode == Keys.Y || e.Shift);
            RefreshZoneLayout();
            e.SuppressKeyPress = true; e.Handled = true; return true;
        }

        if (_zones != null && !e.Control && !e.Alt && e.KeyCode == Keys.N)
        {
            BeginZone(); e.Handled = true; return true;
        }
        if (_zones != null && !e.Control && !e.Alt && (e.KeyCode == Keys.Z || e.KeyCode == Keys.P))
        {
            e.SuppressKeyPress = true; e.Handled = true;
            CancelInteraction();
            // Let WinForms finish suppressing the character before focus crosses to WPF.
            if (!_disposed && !pass.IsDisposed && pass.IsHandleCreated)
            {
                try
                {
                    pass.BeginInvoke((Action)(() =>
                    {
                        if (!_disposed && !pass.IsDisposed) ZonePanelRequested?.Invoke();
                    }));
                }
                catch (InvalidOperationException) when (_disposed || pass.IsDisposed || !pass.IsHandleCreated)
                {
                    // The overlay was torn down before the callback could be queued.
                }
            }
            return true;
        }
        return false;
    }

}
