using System;

using System.Collections.Generic;

using System.Linq;

using System.Diagnostics;

using System.Drawing;

using System.Threading.Tasks;

using System.Windows.Forms;



namespace CanvasDesktop.Overlays;



/// <summary>

/// Coordinator for the overview: owns mode state, camera, inertia, and one

/// OverviewOverlay per physical monitor (each with its own Form + swap chain).

/// </summary>

internal sealed partial class OverviewManager : IDisposable, IOverviewController

{

    private readonly Canvas _mainCanvas;

    private readonly WindowManager _wm;

    private readonly IWindowApi _win32;

    private readonly IAppConfig _appConfig;

    private readonly IScreens _screens;

    private readonly IInputRouter _input;

    private readonly OverviewState _state = new();

    private readonly OverviewCamera _camera;



    public OverviewMode CurrentMode { get { return _state.CurrentMode; } }

    public bool ShowTaskbarInCanvas => _appConfig.ShowTaskbarInCanvas;

    internal bool MotionActive => !_disposed && CurrentMode != OverviewMode.Hidden
        && (IsZoomSettling || _tools.Kind == CanvasInteractionKind.Pan || CurrentMode == OverviewMode.Panning
            || MomentumActive || WindowNavigationActive || IsStartupIntroActive || _tourFlight != null);

    private OverviewModeConfig _cfg { get { return _state.CurrentConfig; } }



    public event Action<OverviewMode, OverviewMode>? BeforeModeChanged;

    public event Action<OverviewMode, OverviewMode>? AfterModeChanged;



    private const double ExtentsPaddingRatio = 0.1;

    private static readonly string[] MyDockFinderProcessHints =

    {

        "mydockfinder",

        "mydock",

        "myfinder"

    };

    private static readonly string[] MyDockFinderExactProcessNames =

    {

        "dock_64",

        "dock"

    };



    // Per-monitor passes

    private readonly List<OverviewOverlay> _passes = new();



    internal IReadOnlyList<string> RenderingBackends

    {

        get

        {

            var backends = new string[_passes.Count];

            for (int i = 0; i < backends.Length; i++)

                backends[i] = _passes[i].Grid?.RenderingBackend ?? "Unavailable";

            return backends;

        }

    }



    internal CanvasCamera ViewCamera => new(_camera.X, _camera.Y, _camera.Zoom);
    internal OverviewCamera Camera => _camera;



    // MMCSS registration for the UI thread while the overview is open —

    // keeps WM_PAINT / mouse-message dispatch on near-realtime scheduling.

    // Released on Hide.

    private IntPtr _mmcssHandle;



    /// <summary>HWNDs of all monitor forms (for IInputRouter.SetExtraPanSurfaces).</summary>

    public IReadOnlyList<IntPtr> MonitorHandles

    {

        get

        {

            var list = new List<IntPtr>(_passes.Count);

            foreach (var p in _passes) list.Add(p.Handle);

            return list;

        }

    }



    // Shared ordered list of canvas windows shown in the overview

    // (arrow navigation, hit testing). Refreshed on Show.

    private readonly OverviewWindowList _windows;



    // All DWM thumbnail state (desktop + taskbars + per-window). Owned here

    // so it can reference _passes; OverviewManager only drives lifecycle.

    private readonly OverviewThumbnails _thumbnails;
    private readonly OverviewTaskbarPreviews _taskbarPreviews;
    private readonly OverviewInputs _inputs;

    private volatile bool _disposed;



    // Pan/drag state (virtual-screen coords)

    private int _panStartVx, _panStartVy;

    private int _dragIndex = -1;
    private bool _windowDragMoved;
    private int _dragStartVx, _dragStartVy;
    private int _resizeIndex = -1;
    private WindowResizeEdge _resizeEdge = WindowResizeEdge.None;
    private WorldRect _resizeInitialWorld;
    private int _resizeOriginVx, _resizeOriginVy;
    private bool _resizeMoved;
    private IntPtr _hoveredResizeWindow;
    private WindowResizeEdge _hoveredResizeEdge;

    private CanvasCamera? _sceneCamera;

    private CanvasCamera SceneCamera => _sceneCamera ?? ViewCamera;

    private void ReconcileVisuals() => _visualFrames.RequestAndFlush();

    private void DrawVisualFrame()
    {
        if (DesktopHandoffPending) return;
        // A synchronous frame can pump messages too. The scheduler defers
        // reentrant invalidations until this frame returns.
        string operation = CameraActivityInProgress ? "OverviewMotionFrameUi" : "OverviewSettledFrameUi";
        long started = Stopwatch.GetTimestamp();
        bool completed = false;
        try
        {
            ReconcileVisualFrame();
            completed = true;
        }
        finally
        {
            _sceneCamera = null;
            PerformanceDiagnostics.Shared.Complete(operation, IntPtr.Zero, started, completed);
        }
    }

    private bool _wasMoving;

    private void ReconcileVisualFrame()
    {
        UpdateGesturePreviews();
        RefreshTutorialScale();
        var camera = ViewCamera;
        _sceneCamera = camera;
        double panX = _visualPanX, panY = _visualPanY;
        _visualPanX = _visualPanY = 0;
        // A stationary tutorial landing is a help view, not a request to park the user's apps.
        var proximityCamera = _tutorialReading && (_startupIntroLanded || GuidedTutorialActive)
            ? _mainCanvas.Camera : camera;

        // A card resize drag moves one card, not the virtual desktop, so it takes the light
        // path as well: no re-projection and no card identity refresh per pointer move.
        bool isMoving = MotionActive || IsAgentCardResizeActive;
        if (!isMoving)
        {
            _wm.SetOverviewViewport(proximityCamera,
                _passes.ConvertAll(p => (p.Screen.Bounds.X, p.Screen.Bounds.Y, p.Screen.Bounds.Width, p.Screen.Bounds.Height)));
            if (_placeholderWorkspace?.SetOverviewCardMode(_wm.OverviewUsesInfoCards) == true)
            {
                _placeholderTitles = _placeholderWorkspace.GetPlaceholderTitles();
                RefreshOverviewWindows();
            }
            RefreshCardIdentities();
            if (_wasMoving)
                _thumbnails.BeginSettle(GetTransitionFocalPoint(camera), camera);
            else if (_thumbnails.IsSettling)
                _thumbnails.AdvanceSettle();
        }
        else
        {
            _thumbnails.CancelSettle();
        }
        _wasMoving = isMoving;

        _thumbnails.Reconcile(camera);
        if (!isMoving && _thumbnails.IsSettling)
        {
            _visualFrames.Request();
        }
        if (_windowInteraction.Active && !PeekWorking && (!_thumbnails.HasLiveSource(_windowInteraction.Window)
            || _wm.UsesCachedPreview(_windowInteraction.Window))) EndWindowInteraction(focus: true);

        RefreshZoneAnnotations();
        UpdateTerminalOverlaysPlacement();
        if (!isMoving) RaiseCanvasPanels();
        // Publish the GPU background camera after DWM properties and the staged

        // annotation scene. This avoids waking it with a partially submitted view.

        if (!_disposed && CurrentMode != OverviewMode.Hidden) UpdateGridCamera(camera, panX, panY);

    }



    private bool _previewRefreshQueued;

    private void OnPreviewChanged()

    {

        if (_disposed || CurrentMode == OverviewMode.Hidden || _previewRefreshQueued || _passes.Count == 0) return;

        var pass = _passes[0];

        if (!pass.IsHandleCreated || pass.IsDisposed) return;

        _previewRefreshQueued = true;

        pass.BeginInvoke((Action)(() =>

        {

            _previewRefreshQueued = false;

            if (!_disposed && CurrentMode != OverviewMode.Hidden)

            {

                _thumbnails.InvalidateCachedSources();

                RefreshOverviewWindows();

                ReconcileVisuals();

            }

        }));

    }



    public OverviewManager(Canvas mainCanvas, WindowManager wm, IWindowApi win32, IInputRouter input, IAppConfig appConfig, IScreens? screens = null,

        Func<bool>? prefersReducedStartupMotion = null, IClock? gestureClock = null, IDwmThumbnailApi? dwm = null,

        IWindowInteractionApi? interactionApi = null, Func<Task<bool>?>? requestDesktopPlacement = null,
        Func<bool>? isSpaceHeld = null, IPlatformLog? log = null)

    {

        _log = log;
        _taskbarPreviews = new(previews =>
        {
            foreach (var pass in _passes) pass.SetTaskbarPreviews(previews);
        }, OnShellTrayPopupShown);
        _mainCanvas = mainCanvas;
        _requestDesktopPlacement = requestDesktopPlacement;

        _wm = wm;

        _win32 = win32;

        _appConfig = appConfig;

        _gestureClock = gestureClock ?? SystemClock.Instance;
        _isSpaceHeld = isSpaceHeld ?? ReadSpaceNavigationKey;

        _inertia = new InertiaTracker(_gestureClock);
        _smoothZoom = new SmoothZoomTracker(_gestureClock);
        _smoothZoom.MaxZoom = _appConfig.MaximumZoom;
        _smoothZoom.AccelerationEnabled = _appConfig.ZoomAcceleration;
        _prefersReducedStartupMotion = prefersReducedStartupMotion ?? (() => !System.Windows.SystemParameters.ClientAreaAnimation);

        _input = input;

        _interactionApi = interactionApi ?? new Win32WindowInteractionApi(log);
        _windowInteraction = new(_interactionApi);
        _peekDwm = dwm ?? new DwmThumbnailApi();
        input.WindowDestroyed += OnInteractionWindowLost;
        input.WindowMinimized += OnInteractionWindowLost;
        input.WindowFocused += OnInteractionForegroundChanged;

        _screens = screens ?? WinFormsScreens.Instance;
        _camera = new OverviewCamera(_screens);
        _camera.MaxZoom = _appConfig.MaximumZoom;

        _visualFrames = new OverviewFrameScheduler(ScheduleVisualFrame, DrawVisualFrame);
        _agentRuntime = new(() => HerdrSessions, new IsolatedAgentEnvironmentBuilder());
        _agentRuntime.Changed += UpdateAgentRuntimeViews;
        // A chat summary change repaints the cards, without recomputing runtime views.
        _agentRuntime.SummaryChanged += () =>
        {
            if (!_disposed) _visualFrames.Request();
        };
        _agentCardController = new(() => _annotationDocument, () => _annotationDesktop(), () => CurrentMode,
            () => IsStartupIntroActive, GetPlacementObstacles, GetContainerZoneForCard, () => HerdrSessions);
        _missionStatus = new(() => HerdrSessions, _agentRuntimeDispatcher,
            () => _missionWindows?.TerminalCard is not null || (CurrentMode == OverviewMode.Zooming && MissionCards().Any()),
            () => CurrentMode == OverviewMode.Zooming || _missionWindows?.TerminalCard is not null,
            () => _agentRuntime.Generation, () => _disposed, ObserveMissionTerminals);
        _missionWindows = new(() => CanvasPanelOwner, () => HerdrSessions, MissionCards,
            () => _passes, () => _screens.PrimaryWorkingArea,
            () => ShouldClampCanvasPanelsBelowTaskbar, SetAiTeamsActive,
            () => TransitionTo(OverviewMode.Hidden, syncCameraOnClose: false), camera => NavigateToCamera(camera),
            () => { if (CurrentMode != OverviewMode.Zooming) _missionStatus.StopTimer(); });
        _terminalOverlays = new(() => HerdrSessions, _layerCoordinator,
            id => ResolveRuntimeCard(id, _annotationDesktop()),
            () => _passes, () => SceneCamera,
            () => ShouldClampCanvasPanelsBelowTaskbar,
            () => _disposed, ToggleAgentConsoleDrawer, SetAgentConsoleMode, ForkAgentChat,
            id =>
            {
                // Retire any still-open Mission Control terminal pane without saving, so its
                // disposal while inspect replaces the window cannot overwrite the docked draft.
                if (_missionWindows.Window?.TerminalPane is AgentChatPane oldChat)
                    oldChat.RetireDraftOwnership();
                if (!_disposed && ResolveRuntimeCard(id, _annotationDesktop()) is { } card)
                    ShowMissionAgent(new MissionAgentCard(card));
            },
            // Collapsed cards read the summary the pane publishes on transcript change.
            (id, summary) => _agentRuntime.PublishSummary(id, summary),
            id => _missionStatus.Connected ? _missionStatus.TerminalFor(id) : null,
            DockAgentTerminalOverlay, () => CurrentMode == OverviewMode.Zooming && !IsStartupIntroActive,
            () => _unifiedDock is { IsAlive: true, IsDockVisible: true } dock ? dock.Bounds : null);
        _trayDrops = new(this);
        _agentPlugTool = new(ProbeAgentPlugDrag, ClassifyAgentPlugDrop, CommitAgentPlugDrop, ClickAgentPlug);
        _agentCardResizeTool = new(ProbeAgentCardResize, PreviewAgentCardResize, CommitAgentCardResize);
        _zoneTool = new ZoneCanvasTool(() => _zones != null,
            () => _zones?.Items ?? Array.Empty<ZoneView>(), ZoneMoveMembers);
        _zoneTool.ShowResizeHandles = ShowProjectResizeHandles;
        _zoneTool.Completed += OnZoneToolCompleted;
        _zoneTool.SelectionChanged += RefreshToolPreview;
        _tools.SetTool(_zoneTool);

        _windows = new OverviewWindowList(mainCanvas, win32);
        _thumbnails = new OverviewThumbnails(_passes, _windows, _camera, _state, _win32, _screens,
            UseCachedOverviewSource, _wm.GetCachedPreviewSource, dwm: dwm, prepareLiveSources: PrepareOverviewLiveSources,
            useNativeSource: handle => !_placeholderTitles.ContainsKey(handle),

            transitionSource: GetCardTransitionSource);

        _wm.Previews.Changed += OnPreviewChanged;

        _wm.AutomaticParkingChanged += OnPreviewChanged;



        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;



        _inputs = new OverviewInputs(this, input, mainCanvas, gestureClock);

        InitializeWindowInteraction();
    }



    public void RefreshConfig()

    {
        if (DesktopHandoffPending) return;
        RefreshGuidianPlaces();
        _camera.MaxZoom = _appConfig.MaximumZoom;
        _smoothZoom.MaxZoom = _appConfig.MaximumZoom;
        _smoothZoom.AccelerationEnabled = _appConfig.ZoomAcceleration;
        if (_camera.Zoom > _camera.MaxZoom) _camera.SetTo(_camera.X, _camera.Y, _camera.MaxZoom);

        if (_inertia.IsActive && !MomentumAllowed) FinishMomentum();
        if (!_appConfig.EnableCanvasPeek) CloseWindowPeek();
        if (CurrentMode != OverviewMode.Hidden)

            ApplyConfig();

    }



    private void OnDisplaySettingsChanged(object? sender, EventArgs e)

    {

        if (_disposed) return;

        if (DesktopHandoffPending)
        {
            _displayChangedDuringDesktopHandoff = true;
            TryRecoverDesktopHandoff();
            return;
        }
        // Monitor topology changed — rebuild passes to match. If overview is

        // open, close it, rebuild, reopen in the previous mode.

        CancelStartupIntro();

        OverviewMode prev = CurrentMode;

        bool wasVisible = prev != OverviewMode.Hidden;



        if (wasVisible)

            TransitionTo(OverviewMode.Hidden, syncCameraOnClose: false);



        foreach (var p in _passes)

        {

            p.Close();

            p.Dispose();

        }

        _passes.Clear();



        // Shell HWNDs may have moved (Progman / WorkerW are recreated on some

        // display changes; secondary taskbars come and go with monitors).

        _thumbnails.InvalidateShellCache();



        // Hidden overview sessions also need to re-evaluate native clipping. A

        // parked window may still be at the edge of a monitor that no longer exists.

        _wm.ReprojectForDisplayChange();



        EnsurePasses();

        WarmupPasses();
        UpdateGuidianNavigation();



        if (wasVisible)

            TransitionTo(prev);

    }



    /// <summary>Pre-initialize D3D11 and grid threads on every monitor.</summary>

    public void Warmup()

    {

        EnsurePasses();

        WarmupPasses();

    }



    /// <summary>Initialize D3D11 per pass and push screen layout to the grid shader.</summary>

    private void WarmupPasses()

    {

        var monitors = new System.Drawing.Rectangle[_passes.Count];

        for (int i = 0; i < _passes.Count; i++)

        {

            var b = _passes[i].Screen.Bounds;

            monitors[i] = new System.Drawing.Rectangle(b.X, b.Y, b.Width, b.Height);

        }



        foreach (var p in _passes)

        {

            p.Warmup(_appConfig.EnableFlipRendering);

            if (p.Grid != null) p.Grid.LowQuality = _appConfig.LowQualityMode;

            p.Grid?.SetScreenLayout(p.OriginX, p.OriginY, p.Screen.Primary, monitors);

        }

    }



    private void EnsurePasses()

    {

        if (_passes.Count > 0) return;

        foreach (var screen in Screen.AllScreens)

        {

            var pass = new OverviewOverlay(screen, useSharedAnnotationClock: true);

            pass.SetDrawingLayers(_drawingLayers);

            pass.SetBackgroundLayer(_backgroundLayer);

            pass.SetIkigaiLayer(_ikigaiLayer);
            pass.MonitorDpiChanged += () =>

            {

                ClearAgentPlugHover(pass);
                ClearAgentContextHover(pass);
                if (!_disposed && CurrentMode != OverviewMode.Hidden) ReconcileVisuals();

            };

            pass.OnSettingsRequested = (owner, zoomOnly) =>
            {
                if (_agentContextSession == null) ShowSettings(zoomOnly, owner);
            };
            pass.Deactivate += (_, _) =>
            {
                if (_hoveredBeacon?.Pass == pass) UpdateBeaconHover(pass, null);
                CheckAgentContextFocusAfterDeactivation(pass);
                if (OwnsAgentPlugDrag && _tools.OwnsSurface(_passes.IndexOf(pass)))
                {
                    CancelAgentPlugDrag(pass);
                    RefreshToolPreview();
                }
                if (_tools.OwnsSurface(_passes.IndexOf(pass)) && TrayDragSource(_selectionTool?.MovePreview) != null)
                    CancelInteraction();
                ClearAgentPlugHover(pass);
                ClearAgentContextHover(pass);
                CloseActiveMenus();
            };
            pass.Activated += (_, _) => RaiseCanvasPanels();
            pass.OnKey = HandleKeyDown;

            pass.OnKeyReleased = HandleKeyUp;

            pass.OnMouseButtonDown = HandleMouseDown;

            pass.OnMouseMoved = HandleMouseMove;
            pass.MouseLeave += (_, _) =>
            {
                if (_hoveredBeacon?.Pass == pass) UpdateBeaconHover(pass, null);
                ClearAgentPlugHover(pass);
                ClearAgentContextHover(pass);
                if (_peekWindow == null) ResetPeekHover();
                if (_hoveredResizeWindow != IntPtr.Zero && _tools.Kind != CanvasInteractionKind.WindowResize)
                {
                    _hoveredResizeWindow = IntPtr.Zero;
                    _hoveredResizeEdge = WindowResizeEdge.None;
                    _visualFrames.Request();
                }
            };
            pass.OnMouseButtonUp = HandleMouseUp;
            pass.IgnoreSecondaryPointerButtons = () => OwnsAgentPlugDrag || (_agentContextSession != null && _tools.Active);

            pass.OnWheel = HandleMouseWheel;
            pass.OnGestureZoom = HandleGestureZoom;

            pass.OnMouseDoubleClicked = HandleDoubleClick;

            pass.OnCaptureLost = _ =>

            {

                ClearAgentPlugHover(pass);
                ClearAgentContextHover(pass);
                if (_desktopStopSurface == pass)
                {
                    ClearDesktopStoppingClick();
                    if (_desktopHandoff is { } close)
                    {
                        close.LoseStoppingClickCapture();
                        TryRecoverDesktopHandoff();
                    }
                    else FinishMomentum();
                    return;
                }
                if (_tools.Kind == CanvasInteractionKind.Pan) CancelInertia();
                if (_interactionCapture == pass) { EndWindowInteraction(focus: true); return; }

                if (_tools.CapturedSurface != _passes.IndexOf(pass)) return;

                CancelInteraction();

            };

            _passes.Add(pass);

        }

    }



    /// <summary>Sync overview camera to the main canvas and update visuals on all passes.</summary>

    public void SyncCamera()

    {

        if (IsStartupIntroActive) { CancelStartupIntro(); return; }

        if (CurrentMode == OverviewMode.Hidden || DesktopHandoffPending) return;

        CancelInteractionCore();
        _camera.SyncFrom(_mainCanvas);



        _visualFrames.Request();

    }



    /// <summary>Single entry point for every mode change.</summary>

    public void TransitionTo(OverviewMode target, bool syncCameraOnClose = true, bool zoomOutOnOpen = false)
    {
        if (DesktopHandoffPending)
        {
            // Exit cleanup can be posted by the lease owner before its placement
            // task continuation reaches Overview.
            if (target == OverviewMode.Hidden && _wm.DesktopPlacementShutdownRequested && !_wm.HasDesktopPlacementReservation)
                ClearDesktopHandoff();
            else
            {
                if (target == OverviewMode.Zooming) TryRecoverDesktopHandoff();
                return;
            }
        }
        TransitionToCore(target, syncCameraOnClose, zoomOutOnOpen);
    }

    private void TransitionToCore(OverviewMode target, bool syncCameraOnClose, bool zoomOutOnOpen, bool desktopPlacementVerified = false)
    {

        if (IsStartupIntroActive && !_openingStartupIntro)

            FinishStartupIntro(refresh: false);

        CancelInertia();
        CancelSmoothZoom();



        OverviewMode from = CurrentMode;
        if (target != from) ResetAgentPlugs();

        if (target != OverviewMode.Zooming && _tour?.Active==true)
        {

            if (!_tutorialSurfaceTransition) PauseGuidedTutorial();syncCameraOnClose=false;
        }

        if (target != OverviewMode.Zooming) { _tutorialOfferVisible=false;_tourPanel?.Hide(); }

        StopWindowNavigation();
        if (!_state.SetMode(target)) return;
        if (target != OverviewMode.Zooming) _terminalOverlays.HideAll();
        _hoveredBeacon = null;
        CancelWebResourcePlacement();


        BeforeModeChanged?.Invoke(from, target);



        if (target == OverviewMode.Hidden)

        {

            HideInternal(syncCamera: syncCameraOnClose && from != OverviewMode.Hidden && !_startupIntroLanded, desktopPlacementVerified);

            _startupIntroLanded = false;

        }

        else if (from == OverviewMode.Hidden)

            ShowInternal(zoomOutOnOpen);
        else

        {
            if (zoomOutOnOpen) ApplyShortcutZoomOut();
            ApplyConfig();

        }


        AfterModeChanged?.Invoke(from, target);
        TutorialSurfaceChanged(from,target);
    }



    private void ApplyShortcutZoomOut()
    {
        if (!_appConfig.EnableShortcutZoomOut) return;
        _camera.ZoomOutForShortcut(_appConfig.ShortcutZoomOutAmount);
    }

    private void ShowInternal(bool zoomOutOnOpen = false)
    {

        _wm.RefreshPreviewState();

        EnsurePasses();

        UpdateCanvasPanelOwners();
        WarmupPasses();



        if (_mmcssHandle == IntPtr.Zero)

            _mmcssHandle = Mmcss.Begin("Window Manager");



        _camera.SyncFrom(_mainCanvas);



        _wm.SuspendReconcile = true;



        if (zoomOutOnOpen) ApplyShortcutZoomOut();
        _thumbnails.Show();



        ApplyConfig();



        foreach (var p in _passes)

        {

            if (_startupIntroFrame is { } intro) p.SetIntroOpacity(intro.RevealOpacity);

            p.Show();

        }

        if (_passes.Count > 0) _passes[0].Activate();

        if (CurrentMode == OverviewMode.Zooming && !_composerWaitingForBrowser)
            RaiseOverviewPassesAboveTopmostWindows();
        else if (CurrentMode == OverviewMode.Panning && _appConfig.ShowTaskbarInCanvas)
            PlaceOverviewPassesAtCeiling();

        RefreshPlaceholderTitles();

        if (ShouldShowScreenFixedWindowsDuringPan)

            RaiseMyDockFinderWindowsAboveOverview();



        OfferTutorialTour();



        foreach (var p in _passes)

            p.Grid?.Start(_camera.X, _camera.Y, _camera.Zoom);

    }



    private void HideInternal(bool syncCamera, bool desktopPlacementVerified)

    {

        // The temporary drawer belongs only to canvas, unlike desktop-capable panels.
        _temporaryDrawer?.ClosePeek();
        _temporaryDrawer?.Hide();
        // Detach panels before hiding or rebuilding their owner.
        UpdateCanvasPanelOwners();
        _taskbarPreviews.SetEnabled(false);
        ClearDesktopStoppingClick();
        RestoreDesktopPanResources();
        CloseSettingsPopup(canvasOnly: true);
        _annotationAnimationTimer?.Stop();
        CancelVisualFrame();
        CloseActiveMenus();

        ResetGesturePreviews();

        _tourPanel?.Hide();

        _tutorialReading = false;

        _previewRefreshQueued = false;

        ClearCardTransitions();

        CancelInteraction();

        _annotationCards = Array.Empty<PlaceholderAnnotation>();

        _unifiedDock?.Panel.CloseDropDowns();

        HideAnnotationUi();

        foreach (var p in _passes) p.HideZones();

        foreach (var p in _passes)

        {

            if (p.Grid != null) p.Grid.OnFrameTick = null;

            p.Grid?.Stop();

        }



        if (syncCamera)

        {

            var (vx, vy) = _camera.ViewportCamera;

            _mainCanvas.SetCamera(vx, vy);

        }



        CommitOverviewHandoff(desktopPlacementVerified);

        _wm.SuspendReconcile = false;

        _wm.SuspendProjection = false;



        _thumbnails.Hide();

        _wm.Previews.ReleaseSurfaces();

        foreach (var p in _passes)

            p.Hide();

        _windows.Clear();



        if (_mmcssHandle != IntPtr.Zero)

        {

            Mmcss.Revert(_mmcssHandle);

            _mmcssHandle = IntPtr.Zero;

        }

    }



    private void CommitOverviewHandoff(bool desktopPlacementVerified)
    {
        long started = Stopwatch.GetTimestamp();
        bool completed = false;
        try
        {
            _wm.ReleaseLivePreviewWindowsForHandoff();
            _wm.SetOverviewViewport(null);
            _placeholderWorkspace?.SetOverviewCardMode(false);
            if (!desktopPlacementVerified) _mainCanvas.Commit();
            completed = true;
        }
        finally
        {
            PerformanceDiagnostics.Shared.Complete("OverviewPlacementHandoffUi", IntPtr.Zero, started, completed);
        }
    }

    /// <summary>
    /// Indicates whether the overview overlay must enable WS_EX_LAYERED to prevent Windows DWM
    /// and modern graphics runtimes (Chromium, Edge, WPF/Direct3D) from applying background occlusion throttling (~1 FPS)
    /// to the source app. Required during Panning, startup animations, window interaction, and PeekWorking ("Work here").
    /// </summary>
    private bool RequiresDwmOcclusionBypass =>
        CurrentMode == OverviewMode.Panning || IsStartupIntroActive || _windowInteraction.Active || PeekWorking;

    private void ApplyConfig()

    {
        _camera.MaxZoom = _appConfig.MaximumZoom;
        _smoothZoom.MaxZoom = _appConfig.MaximumZoom;
        _smoothZoom.AccelerationEnabled = _appConfig.ZoomAcceleration;

        _taskbarPreviews.SetEnabled(_appConfig.ShowTaskbarInCanvas);
        UpdateDesktopPanResources();
        _wm.SuspendProjection = true;
        RefreshOverviewWindows();



        // WS_EX_LAYERED is added in Panning and removed in Zooming. Panning

        // is where background-throttle freezes were seen after losing

        // foreground (click lands on an underlying window on drag release);

        // layered compositing seems to keep DWM driving the overlay. Zooming

        // holds foreground itself so it doesn't need the layered cost.

        if (CurrentMode != OverviewMode.Zooming)

        {

            CloseSettingsPopup(canvasOnly: true);
            CancelInteraction();

            _unifiedDock?.Panel.CloseDropDowns();

            HideAnnotationUi();

            foreach (var p in _passes) p.HideZones();

        }

        bool wantLayered = RequiresDwmOcclusionBypass;

        bool wantNoActivate = CurrentMode == OverviewMode.Panning || _windowInteraction.Active;

        foreach (var p in _passes)

        {

            if (p.Grid != null)

            {

                p.Grid.DrawGrid = _cfg.GridVisible;

                p.Grid.LowQuality = _appConfig.LowQualityMode;

            }

            p.SetTaskbarVisible(_appConfig.ShowTaskbarInCanvas);
            p.SetModeStyle(wantLayered, wantNoActivate);

            // The desktop camera now moves previews only. Own the stopping
            // click so it cannot target a native window at its old position.
            p.SetClickThrough(false);
        }

        ReconcileVisuals();

        if (CurrentMode == OverviewMode.Panning && AnyPassVisible())
        {
            if (_appConfig.ShowTaskbarInCanvas)
                PlaceOverviewPassesAtCeiling();
            if (ShouldShowScreenFixedWindowsDuringPan)
                RaiseMyDockFinderWindowsAboveOverview();
        }
        else if (CurrentMode == OverviewMode.Zooming && AnyPassVisible() && !_composerWaitingForBrowser)

            RaiseOverviewPassesAboveTopmostWindows();



        // Both visible modes own pointer input and render their own camera.
        // Native windows are committed once, under the overlay, when it closes.
        _wm.SuspendProjection = true;
    }



    private bool AnyPassVisible()

    {

        foreach (var p in _passes)

        {

            if (p.Visible) return true;

        }

        return false;

    }



    private bool ShouldShowScreenFixedWindowsDuringPan

    {

        get { return CurrentMode == OverviewMode.Panning && _appConfig.ShowScreenFixedWindowsDuringPan; }

    }



    private void PlaceOverviewPassesAtCeiling()
    {
        bool clampBelowTaskbar = _appConfig.ShowTaskbarInCanvas;
        foreach (var p in _passes)
        {
            if (p.IsHandleCreated)
                CanvasZOrder.PlaceAtCeiling(p.Handle, clampBelowTaskbar);
        }
    }

    private void RaiseOverviewPassesAboveTopmostWindows()
    {
        bool clampBelowTaskbar = _appConfig.ShowTaskbarInCanvas;
        PlaceOverviewPassesAtCeiling();

        foreach (var p in _passes)
        {
            if (p.IsHandleCreated && p.Visible)
                p.RaiseOwnedChrome(clampBelowTaskbar);
        }

        RaiseCanvasPanels();
    }

    private void OnShellTrayPopupShown(IntPtr popup)
    {
        if (_disposed || CurrentMode == OverviewMode.Hidden || !_appConfig.ShowTaskbarInCanvas
            || _composerWaitingForBrowser || popup == IntPtr.Zero)
            return;

        bool anyPassAbovePopup = false;
        foreach (var p in _passes)
        {
            if (p.IsHandleCreated && p.Visible && p.IsAnySurfaceAbove(popup))
            {
                anyPassAbovePopup = true;
                break;
            }
        }

        if (anyPassAbovePopup)
        {
            RaiseOverviewPassesAboveTopmostWindows();
            if (ShouldShowScreenFixedWindowsDuringPan)
                RaiseMyDockFinderWindowsAboveOverview();
            return;
        }

        // Even if all passes are already below the popup, floating panels or MinimapOverlay
        // (which floats over the bottom-right tray area) may still sit above the popup.
        RaiseCanvasPanels();
    }



    private void RaiseMyDockFinderWindowsAboveOverview()

    {

        var windows = new List<IntPtr>();

        uint ownPid = (uint)Environment.ProcessId;



        _win32.EnumWindows(hWnd =>

        {

            if (IsMyDockFinderWindow(hWnd, ownPid))

                windows.Add(hWnd);

            return true;

        });



        HWND topMost = (HWND)new IntPtr(-1);

        var flags =

            SET_WINDOW_POS_FLAGS.SWP_NOMOVE |

            SET_WINDOW_POS_FLAGS.SWP_NOSIZE |

            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |

            SET_WINDOW_POS_FLAGS.SWP_NOSENDCHANGING;



        // EnumWindows is topmost-first; raising bottom-to-top preserves the

        // dock/finder order while still putting the group above the overlay.

        for (int i = windows.Count - 1; i >= 0; i--)

        {

            PInvoke.SetWindowPos((HWND)windows[i], topMost, 0, 0, 0, 0, flags);

        }

    }



    private bool IsMyDockFinderWindow(IntPtr hWnd, uint ownPid)

    {

        if (!_win32.IsWindowVisible(hWnd))

            return false;



        uint pid = _win32.GetWindowProcessId(hWnd);

        if (pid == 0 || pid == ownPid)

            return false;



        if (!IsMyDockFinderProcess(pid))

            return false;



        int style = _win32.GetWindowStyle(hWnd);

        if ((style & (int)WINDOW_STYLE.WS_MINIMIZE) != 0)

            return false;



        var (_, _, w, h) = _win32.GetWindowRect(hWnd);

        return w > 0 && h > 0;

    }



    private bool IsMyDockFinderProcess(uint pid)

    {

        var (name, exe) = _win32.GetProcessInfo(pid);

        return IsMyDockFinderProcessName(name) || IsMyDockFinderProcessName(exe);

    }



    private static bool IsMyDockFinderProcessName(string value)

    {

        if (string.IsNullOrWhiteSpace(value))

            return false;



        string normalized = value.Trim();

        if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))

            normalized = normalized[..^4];



        foreach (string name in MyDockFinderExactProcessNames)

        {

            if (string.Equals(normalized, name, StringComparison.OrdinalIgnoreCase))

                return true;

        }



        foreach (string name in MyDockFinderProcessHints)

        {

            if (value.Contains(name, StringComparison.OrdinalIgnoreCase))

                return true;

        }



        return false;

    }



    /// <summary>

    /// Raise the window at the given _windows index in both the system

    /// z-order and the overview thumbnail draw order; move its entry to index 0.

    /// </summary>

    private void BringWindowToFront(int index)

    {

        if (index <= 0 || index >= _windows.Count) return;



        IntPtr hWnd = _windows.Windows[index].HWnd;

        _windows.MoveToFront(index);



        // System z-order — HWND_TOP (0), no move/size/activate

        PInvoke.SetWindowPos((HWND)hWnd, HWND.Null, 0, 0, 0, 0,

            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);



        _thumbnails.BringToFront(hWnd);

        ReconcileVisuals();

    }



    // ==================== INPUT ====================



    public void Dispose()

    {

        if (_disposed) return;

        _disposed = true;
        _annotationAnimationTimer?.Stop();
        ResetAgentPlugs();

        _input.WindowDestroyed -= OnInteractionWindowLost;

        _input.WindowMinimized -= OnInteractionWindowLost;

        _input.WindowFocused -= OnInteractionForegroundChanged;

        _interactionMenu?.Dispose();

        _wm.Previews.Changed -= OnPreviewChanged;

        _wm.AutomaticParkingChanged -= OnPreviewChanged;

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

        if (_zones != null) _zones.Changed -= RefreshZoneAnnotations;

        if (_placeholderWorkspace != null)

        {

            _placeholderWorkspace.Changed -= RefreshPlaceholderTitles;

            _placeholderWorkspace.ZoneLayoutRecorded -= OnZoneLayoutRecorded;
            _placeholderWorkspace.TemporaryWindowsArrived -= OnTemporaryWindowsArrived;
            _placeholderWorkspace.AdditionalPlacementObstacles = null;
        }

        var failures = new List<Exception>();

        void Attempt(Action action) { try { action(); } catch (Exception ex) { failures.Add(ex); } }

        Attempt(() => CloseWindowPeek());
        Attempt(() => _peekTimer?.Dispose());
        Attempt(_taskbarPreviews.Dispose);
        Attempt(() => _temporaryDrawer?.Dispose());
        Attempt(DisposeInventory);
        Attempt(CancelVisualFrame);

        Attempt(() => _windowFlightTimer?.Dispose());
        Attempt(() => CloseSettingsPopup());
        Attempt(ResetGesturePreviews);

        Attempt(() => _gestureSettleTimer?.Dispose());

        Attempt(() => _visualFrameTimer?.Dispose());

        Attempt(DisposeGuidedTutorial);

        Attempt(DisposeBackgrounds);
        Attempt(DisposeAnnotations);
        Attempt(() => { _skillsPicker?.Dispose(); _skillsPicker = null; });
        Attempt(() => { _skillLibrary?.Dispose(); _skillLibrary = null; });
        Attempt(StopAgentCliServer);
        Attempt(CloseTerminalOverlays);

        Attempt(() => FinishStartupIntro(refresh: false));

        Attempt(() =>

        {

            if (CurrentMode != OverviewMode.Hidden)

                TransitionTo(OverviewMode.Hidden, syncCameraOnClose: false);

        });

        Attempt(() => _cameraBookmarkFeedback?.Dispose());
        Attempt(() => { CancelInteraction(); });

        _annotationCards = Array.Empty<PlaceholderAnnotation>();

        _zoneTool.Completed -= OnZoneToolCompleted;
        _zoneTool.SelectionChanged -= RefreshToolPreview;

        Attempt(ClearCardTransitions);

        Attempt(() => _cardAnimationTimer?.Dispose());

        Attempt(() => _windowContextMenu?.Dispose());

        Attempt(_inputs.Dispose);

        Attempt(ClearDesktopStoppingClick);
        Attempt(RestoreDesktopPanResources);
        Attempt(CancelInertia);
        Attempt(CancelSmoothZoom);
        Attempt(() => { _smoothZoomTimer?.Dispose(); _smoothZoomTimer = null; });

        Attempt(() => { _momentumTimer?.Dispose(); _momentumTimer = null; });
        // HideInternal may have failed after the state changed to Hidden.

        // Retry native ownership cleanup independently of that transition.

        Attempt(_thumbnails.Hide);

        Attempt(_wm.Previews.ReleaseSurfaces);

        Attempt(() =>

        {

            if (_mmcssHandle != IntPtr.Zero)

            {

                Mmcss.Revert(_mmcssHandle);

                _mmcssHandle = IntPtr.Zero;

            }

        });

        foreach (var p in _passes)

        {

            if (p.Grid != null) p.Grid.OnFrameTick = null;

            Attempt(p.Dispose);

        }

        _passes.Clear();

        if (failures.Count > 0) throw new AggregateException("Overview resource cleanup failed.", failures);

    }



}

