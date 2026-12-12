using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using CanvasDesktop.Dictation;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private AnnotationPersistence? _annotationStore;
    private bool _annotationLastSaveSucceeded;
    private long _annotationSavedRevision = -1;
    private AnnotationDocument? _annotationDocument;
    private AnnotationCanvasTool? _annotationTool;
    private ConnectionCanvasTool? _connectionTool;
    private ICanvasTool? _annotationRouter;
    private CanvasAnnotationLayer? _annotationLayer;
    private IkigaiOverviewLayer? _ikigaiLayer;
    private DissolutionEffectLayer? _dissolutionLayer;
    private ITeamTelemetryProvider? _telemetryProvider;
    private TeamPodService? _teamPods;
    internal ITeamTelemetryProvider? TelemetryProvider => _telemetryProvider;
    private bool _isAiTeamsActive;
    internal bool IsAiTeamsActive => _isAiTeamsActive;

    internal void SetAiTeamsActive(bool active)
    {
        _isAiTeamsActive = active;
        _unifiedDock?.Panel.SetAiTeamsActive(active);
    }
    private Guid _mainDesktopId;
    private Func<Guid> _annotationDesktop=()=>Guid.Empty;
    private bool IsMainDesktop => _mainDesktopId == Guid.Empty || _annotationDesktop() == _mainDesktopId;
    private IVirtualDesktops? _annotationDesktops;
    private DesktopStateCache? _annotationDesktopState;
    private UnifiedDockWindow? _unifiedDock;
    internal UnifiedDockWindow? UnifiedDock => _unifiedDock;
    private CanvasControlsPopup? _controlsPopup;
    internal CanvasControlsPopup? ControlsPopup => _controlsPopup;
    private AnnotationTextEditor? _annotationEditor;
    private AnnotationShapeEditor? _shapeEditor;
    private long _annotationEditGeneration;
    private bool _reconcilingArrows;
    private string? _annotationError;
    public bool CanvasInputSuspended => _agentContextSession != null || DesktopHandoffPending || BackgroundEditorVisible || CanvasEditorInputSuspended;
    public bool OverviewHotkeySuspended => (CanvasEditorInputSuspended && _composerWindow == null) || _backgroundEditor?.IsChoosingImage == true;
    private bool CanvasEditorInputSuspended => _missionWindows.Window?.IsActive == true || PeekWorking || PlacingWebResource || _webResourceDialogOpen || _desktopStopSurface != null || _settingsWindow?.IsVisible == true || _composerWindow != null || _annotationEditor != null || _shapeEditor != null || _fullOutputWindow != null || (_annotationTool?.HasPendingInteraction == true) || (_selectionTool?.HasPendingInteraction == true) || (_connectionTool?.HasPendingInteraction == true);

    internal AnnotationDocument? Annotations => _annotationDocument;
    private bool HiddenByPlugDocking(CanvasAnnotation item) => _annotationDocument?.IsHiddenByPlugDocking(item) == true;
    internal AnnotationCanvasTool? AnnotationTool => _annotationTool;
    internal ConnectionCanvasTool? ConnectionTool => _connectionTool;
    internal AnnotationTextEditor? AnnotationEditor => _annotationEditor;
    internal AnnotationShapeEditor? ShapeEditor => _shapeEditor;

    public void AttachAnnotations(IVirtualDesktops desktops,string? path=null, DesktopStateCache? stateCache=null)
    {
        if(_annotationDocument!=null) throw new InvalidOperationException("Annotations are already attached.");
        _annotationDesktop=()=>stateCache?.CurrentDesktopId ?? desktops.CurrentDesktopId;
        if (_mainDesktopId == Guid.Empty) _mainDesktopId = _annotationDesktop();
        _annotationDesktopState=stateCache;
        _annotationDesktops=stateCache == null ? desktops : null;
        _annotationStore=new(path??Path.Combine(AppConfig.ConfigDir,"annotations.json"));
        _cameraBookmarks=new(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path??Path.Combine(AppConfig.ConfigDir,"annotations.json")))!,"camera-bookmarks.json"));
        _annotationDocument=_annotationStore.Document;
        if (_annotationStore.Status == null) _annotationSavedRevision = _annotationDocument.Revision;
        _annotationTool = new(_annotationDocument, _annotationDesktop, item => AnnotationVisual.FitText(item), ResolveArrowEndpoint,
            card => AgentCardContext.ProjectAt(_placeholderWorkspace?.Document.Zones ?? [], card)?.ProjectFolderPath);
        _annotationTool.SetMode(AnnotationMode.Select);
        _connectionTool=new(_annotationDocument,_annotationDesktop,SelectionItems,Selection);
        _connectionTool.ConnectionCreated += OnConnectionCreated;
        try
        {
            _telemetryProvider = new WindowsNativeTelemetryProvider();
            if (_placeholderWorkspace != null)
            {
                _teamPods = new(_placeholderWorkspace, _annotationDocument);
            }
            _telemetryProvider.TelemetryUpdated += _ =>
            {
                if (_disposed) return;
                if (_passes.Count > 0 && _passes[0].IsHandleCreated)
                {
                    try
                    {
                        Action action = () =>
                        {
                            if (_disposed) return;
                            RefreshTeamTelemetry();
                            ReconcileVisuals();
                            _terminalOverlays.ApplyAgentStates();
                        };
                        if (_passes[0].InvokeRequired)
                            _passes[0].BeginInvoke(action);
                        else
                            action();
                    }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                }
            };
        }
        catch { }
        _annotationLayer=new(_annotationDocument,_annotationTool,_annotationDesktop,()=>CurrentMode==OverviewMode.Zooming && !IsStartupIntroActive, id => _composerPreviewIds.Contains(id) || _annotationEditor?.CurrentItem.Id == id, () => _windows.Windows.Where(w => !w.ScreenFixed).Select(w => new CanvasRect(w.World.X, w.World.Y, w.World.W, w.World.H)).ToArray(), () => _connectionTool?.Preview, item => _telemetryProvider?.GetReportForCard(item));
        _dissolutionLayer=new(()=>_appConfig.ReduceStartupMotion || _appConfig.LowQualityMode || _prefersReducedStartupMotion());
        AttachSelection();
        AttachAgentSessions();
        AttachGuidian();
        _annotationRouter=new OverviewAnnotationToolRouter(_annotationTool,_zoneTool,_selectionTool!, _connectionTool, () => { if (_annotationTool.SelectedId is {} id) Selection.Replace([new(CanvasItemKind.Annotation,id)]); });
        _composerLayer = new(() => CurrentMode == OverviewMode.Zooming && !IsStartupIntroActive);
        _missionCards = new(MissionCards, MissionReport, MissionRuntimeLabel, ResolveCardFolder, IsAgentSessionLive,
            GetAgentTerminal, role => HerdrSessions.FindAgent(role), SampleAgentPlugs, HasAnimatedAgentPlugs,
            card => ResolveCardSkills(card.Layout), _agentRuntime.SummaryFor);
        _drawingLayers=[_annotationLayer, _missionCards, _dissolutionLayer!, _composerLayer, _selectionLayer!, _interactionLayer!];
        _ikigaiLayer ??= new IkigaiOverviewLayer(() => CurrentMode == OverviewMode.Zooming && !IsStartupIntroActive && IsMainDesktop);
        foreach(var pass in _passes)
        {
            pass.SetDrawingLayers(_drawingLayers);
            pass.SetIkigaiLayer(_ikigaiLayer);
        }
        _tools.SetTool(_annotationRouter);
        _annotationDocument.Changed+=OnAnnotationsChanged;
        _annotationTool.EditTextRequested+=QueueAnnotationTextEdit;
        if (_annotationDesktopState != null) _annotationDesktopState.AfterStateLoaded += OnAnnotationDesktopChanged;
        else desktops.DesktopChanged += OnAnnotationDesktopChanged;
        AgentRuntimeDocumentChanged();
        AfterModeChanged += OnTeamTelemetryModeChanged;
        RefreshTeamTelemetry();
    }
    private void OnTeamTelemetryModeChanged(OverviewMode from, OverviewMode to)
    {
        if (to == OverviewMode.Zooming) { RefreshTeamTelemetry(); _missionStatus.Update(); }
        else { CloseMissionControl(); _missionStatus.StopTimer(); }
    }
    private void RefreshTeamTelemetry()
    {
        if (_telemetryProvider == null) return;
        try { _teamPods?.Reconcile(_telemetryProvider.Current, _annotationDesktop()); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        { _annotationError = "Team pod could not be created: " + ex.Message; }
        ReconcileVisuals();
    }
    private void OnConnectionCreated(CanvasAnnotation arrow)
    {
        // Connectors are styled in the dock's properties shelf only. Opening the text
        // formatting window here offered settings that never affect an arrow and duplicated
        // the shelf for the same connector.
        Selection.Replace([new(CanvasItemKind.Annotation, arrow.Id)]);
        _annotationTool?.Select(arrow.Id);
        RefreshToolPreview();
    }
    private void OnAnnotationsChanged()
    {
        AgentRuntimeDocumentChanged();
        UpdateAgentSessionCards();
        ValidateAgentPlugDrag();
        ValidateAgentContext();
        SyncAgentPlugTargets(ReduceOverviewMotion, _gestureClock.TickCount64, retarget: true);
        _annotationTool?.PruneDockedSelection();
        if (_connectionTool?.PruneDockedHandles() == true)
        {
            _tools.Cancel();
            ApplyPointerCapture();
        }
        if (_dockedTrayEdit is { } docked && DockedEditorPlacement(docked) == null)
            CancelAnnotationEdit();
        ObserveTourNotes();
        _annotationLastSaveSucceeded = _annotationStore?.Save() == true;
        if (_annotationLastSaveSucceeded) _annotationSavedRevision = _annotationDocument!.Revision;
        if (_annotationDocument!.LastChange==AnnotationChangeKind.Edit) _placeholderWorkspace?.ClearZoneRedoHistory(_annotationDocument.LastChangedDesktop);
        var available=SelectionItems().Select(i=>i.Key).ToHashSet();
        Selection.Replace(Selection.Ids.Where(available.Contains).ToArray());
        _composerWindow?.CanvasChanged(CurrentComposerNotes(), CurrentComposerReferences(), Selection.Ids, Selection.Ids.Count == 0 ? _annotationTool?.SelectedId : null);
        if (_annotationDocument!.LastChange==AnnotationChangeKind.Edit) ReconcileConnectedArrows();
        RefreshToolPreview();
    }
    private void OnAnnotationDesktopChanged()
    {
        _guidianNavigation.Clear();
        _guidianNavigation.EndFlight(_windowFlight, completed: false);
        RefreshGuidianPlaces();
        ResetAgentRuntime();
        ResetAgentPlugs();
        PauseGuidedTutorial();
        CancelCanvasComposer(); CancelInteraction(); Selection.SwitchDesktop(_annotationDesktop()); CloseMissionControl(); _proximityCircle=null; _annotationTool?.ClearSelection(); _annotationTool?.SetMode(AnnotationMode.Select);
        RefreshToolPreview();
    }
    internal void SelectAnnotationMode(AnnotationMode mode)
    {
        if(_annotationTool==null) return;
        if (_annotationEditor is {} activeEditor && !activeEditor.Complete(true, returnFocus: false)) return;
        if (mode == AnnotationMode.Navigate) mode = AnnotationMode.Select;
        _backgroundTool?.Deselect();
        StopTutorialTravel();
        CancelInteraction(); _zoneTool.Cancel(); _annotationTool.SetMode(mode); _annotationError=null;
        if (mode is not (AnnotationMode.Navigate or AnnotationMode.Select)) Selection.Clear();
        else if (mode==AnnotationMode.Select && Selection.Ids.Count==1 && Selection.Ids.First().Kind==CanvasItemKind.Annotation)
            _annotationTool.Select(Selection.Ids.First().Id);
        _tools.SetTool(_annotationRouter); RefreshToolPreview(); FocusOverview();
    }
    private void FocusOverview()
    {
        if(!_disposed && CurrentMode==OverviewMode.Zooming && _missionWindows.Window?.IsActive != true) _passes.FirstOrDefault(p=>p.Visible)?.Activate();
    }
    private string? AnnotationHint => PeekWorking ? "Working in Canvas Peek · Mouse and keyboard go to app · Choose Return to resume the canvas" : _windowInteraction.Active
        ? "Interacting: mouse and keyboard go to app  ·  Drag header: move  ·  Ctrl+click: select  ·  Esc: Arrange"
        : _interactionError ?? (_interactMode && InteractionToolReady ? "Interact: click live content  ·  Drag header: move window  ·  Ctrl+click: select  ·  Esc: Arrange" : null) ?? (_annotationTool?.Mode switch
    {
        AnnotationMode.Select => $"{Selection.Ids.Count} selected  ·  Drag empty space: select  ·  Ctrl+click: toggle  ·  Drag: move  ·  Border dot: connect  ·  Space / Right drag: pan  ·  Middle drag: pan",
        AnnotationMode.Arrow => "Drag to draw an arrow  ·  Shift: constrain direction  ·  Middle drag: pan  ·  Esc: Select mode",
        AnnotationMode.Rectangle or AnnotationMode.Ellipse => "Drag to draw a shape  ·  Shift: equal sides  ·  Middle drag: pan  ·  Esc: Select mode",
        AnnotationMode.Text => "Click and type to add a note  \u00b7  Click outside: finish  \u00b7  Corners: scale text  \u00b7  Esc: cancel  \u00b7  Middle drag: pan",
        AnnotationMode.Navigate => $"{Selection.Ids.Count} selected  ·  Drag empty space: select  ·  Ctrl+click: toggle  ·  Drag: move  ·  Space / Right drag: pan  ·  Middle drag: pan",
        _ => null
    });
    private void HideAnnotationUi()
    {
        if (_unifiedDock?.IsAlive == true) _unifiedDock.Present(false);
        _controlsPopup?.Hide();
    }

    private void RefreshAnnotationUi()
    {
        if(_annotationTool==null) return;
        if(_disposed || CurrentMode!=OverviewMode.Zooming || IsStartupIntroActive || _composerWaitingForBrowser
            || _annotationEditor != null || _agentContextSession != null)
        {
            HideAnnotationUi();
            return;
        }
        var pass=_passes.FirstOrDefault(p=>p.Visible && p.Screen.Primary)??_passes.FirstOrDefault(p=>p.Visible);
        if(pass==null) return;
        var area=pass.Screen.WorkingArea;
        var toolbarArea = _appConfig.ShowTaskbarInCanvas ? area : pass.Screen.Bounds;
        RefreshDock(pass, area, toolbarArea);
    }

    private void RefreshDock(OverviewOverlay pass, Rectangle area, Rectangle toolbarArea)
    {
        if (_unifiedDock == null || !_unifiedDock.IsAlive)
        {
            _unifiedDock?.Dispose();
            var work = new ScreenRect(area.Left, area.Top, area.Width, area.Height);
            _unifiedDock = new UnifiedDockWindow(work) { ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar };
            _unifiedDock.KeyPressed += keys =>
            {
                // The dock can own keyboard focus after a click; route its keys through the
                // single canvas shortcut implementation instead of duplicating the table.
                // Resolve the pass on every key so a monitor change cannot leave a stale target.
                var target = _passes.FirstOrDefault(p => p.Visible && p.Screen.Primary) ?? _passes.FirstOrDefault(p => p.Visible);
                if (target == null) return false;
                var args = new KeyEventArgs(keys);
                HandleKeyDown(target, args);
                return args.Handled;
            };
            _unifiedDock.SetCanvasOwner(CanvasPanelOwner);
            _unifiedDock.Panel.InteractionModeRequested += SetInteractMode;
            _unifiedDock.Panel.ControlsClicked += () => ToggleControlsPopup(pass);
            _unifiedDock.Panel.ModeRequested += SelectAnnotationMode;
            _unifiedDock.Panel.ComposerRequested += () => OpenCanvasComposer();
            _unifiedDock.Panel.AiTeamsToggled += () => ToggleAiTeams();
            _unifiedDock.Panel.AgentSessionsToggled += ToggleAgentSessions;
            _unifiedDock.Panel.WebResourceRequested += ShowAddWebResource;
            _unifiedDock.Panel.BackgroundsRequested += () => BackgroundsRequested?.Invoke();
            _unifiedDock.Panel.ProjectsRequested += () => ZonePanelRequested?.Invoke();
            _unifiedDock.Panel.ExportAllWorkflowsRequested += () => ExportCurrentWorkflowToClipboard(null);
            _unifiedDock.Panel.ImportWorkflowRequested += ShowImportWorkflowDialog;
            _unifiedDock.Panel.NearbyRequested += radius => SelectNearby(radius);
            _unifiedDock.Panel.SetSelectionRadius(_selectionRadius);
            _unifiedDock.Panel.ColorRequested += color => ChangeAnnotationStyle(color, SelectedDockAnnotation()?.Stroke ?? _annotationTool?.Stroke ?? 3);
            _unifiedDock.Panel.StrokeRequested += stroke => ChangeAnnotationStyle(SelectedDockAnnotation()?.Color ?? _annotationTool?.Color ?? "#FBBF24", stroke);
            _unifiedDock.Panel.RoutingRequested += ChangeConnectorRouting;
            _unifiedDock.Panel.DefaultStyleRequested += UseSelectedConnectorAsDefault;
            _unifiedDock.Panel.EditRequested += () => { if (_annotationTool?.Selected is {} item) { if (item.Kind == AnnotationKind.Text) QueueAnnotationTextEdit(item); else if (item.Kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse) QueueAnnotationShapeEdit(item); } };
            _unifiedDock.Panel.FontSizeRequested += ChangeAnnotationFontSize;
            _unifiedDock.Panel.TextAlignRequested += align => ChangeAnnotationTextStyle(align: align);
            _unifiedDock.Panel.EmphasisRequested += emphasis => ChangeAnnotationTextStyle(emphasis: emphasis);
            _unifiedDock.Panel.CardFillRequested += fill => ChangeAnnotationTextStyle(fill: fill);
            _unifiedDock.Panel.UndoRequested += () => AnnotationHistory(false);
            _unifiedDock.Panel.RedoRequested += () => AnnotationHistory(true);
            _unifiedDock.Panel.CutRequested += () => CutSelectedAnnotations();
            _unifiedDock.Panel.CopyRequested += () => CopySelectedAnnotations();
            _unifiedDock.Panel.PasteRequested += () => PasteAnnotations();
            _unifiedDock.Panel.DeleteRequested += DeleteAnnotation;
            _unifiedDock.Panel.RetrySaveRequested += () =>
            {
                _annotationStore?.Save(); RefreshAnnotationUi();
                if (_annotationStore?.Status is {} message) MessageBox.Show(pass, message, "Canvas annotations");
                FocusOverview();
            };
        }
        _unifiedDock.SetCanvasOwner(CanvasPanelOwner);
        _unifiedDock.Panel.SetInteractMode(_interactMode);
        _unifiedDock.Panel.SetAiTeamsActive(_isAiTeamsActive);
        _unifiedDock.Panel.UpdateState(BuildDockState());
        _unifiedDock.Present(true, new ScreenRect(toolbarArea.Left, toolbarArea.Top, toolbarArea.Width, toolbarArea.Height), _appConfig.ShowTaskbarInCanvas);
        RegisterCanvasLayers();
        _layerCoordinator.RaiseAbove(CanvasLayerTier.DockAndToolbars);
    }

    /// <summary>Focused annotation whose live style the edit shelf must mirror.</summary>
    private CanvasAnnotation? SelectedDockAnnotation()
    {
        var ids = Selection.Ids.Where(id => id.Kind == CanvasItemKind.Annotation).Select(id => id.Id).ToHashSet();
        if (ids.Count > 0 && _annotationDocument != null)
        {
            var focused = _annotationDocument.Items.LastOrDefault(a => ids.Contains(a.Id) && a.DesktopId == _annotationDesktop()
                && !a.InInventory && a.AgentTaskId.Length == 0 && !HiddenByPlugDocking(a));
            if (focused != null) return focused;
        }
        return _annotationTool?.Selected;
    }

    /// <summary>
    /// The shelf edits every selected element that shares the focused element's kind, so a
    /// same-kind multi-selection is restyled at once. Mixed selections leave the other kinds alone.
    /// </summary>
    private Guid[] DockStyleTargets()
    {
        var focused = SelectedDockAnnotation();
        if (focused == null || _annotationDocument == null) return [];
        var ids = Selection.Ids.Where(id => id.Kind == CanvasItemKind.Annotation).Select(id => id.Id).ToHashSet();
        if (ids.Count < 2) return [];
        var group = _annotationDocument.Items.Where(a => ids.Contains(a.Id) && a.DesktopId == _annotationDesktop()
            && !a.InInventory && a.AgentTaskId.Length == 0 && a.Kind == focused.Kind && !HiddenByPlugDocking(a)).ToArray();
        return group.Select(a => a.Id).ToArray();
    }

    internal CanvasDockState BuildDockState()
    {
        // The shelf must read the selected element's live style. Falling back to the
        // tool's own style is only correct while nothing is selected (creation mode).
        var selected = SelectedDockAnnotation();
        return new CanvasDockState(
            _annotationTool?.Mode ?? AnnotationMode.Select, _annotationError ?? _annotationStore?.Status, Selection.Ids.Count, selected,
            selected?.Color ?? _annotationTool?.Color ?? "#FBBF24",
            selected?.Stroke ?? _annotationTool?.Stroke ?? 3,
            selected?.FontSize ?? _annotationTool?.FontSize ?? 18,
            selected?.TextAlign ?? _annotationTool?.TextAlign ?? AnnotationTextAlign.Left,
            selected?.Emphasis ?? _annotationTool?.Emphasis ?? AnnotationTextEmphasis.Normal,
            selected?.CardFill ?? _annotationTool?.CardFill ?? AnnotationCardFill.Solid,
            CanUndo: (_annotationDocument?.HistoryOrder(_annotationDesktop(), false) ?? 0) > 0 || (_placeholderWorkspace?.ZoneHistoryOrder(false) ?? 0) > 0,
            CanRedo: (_annotationDocument?.HistoryOrder(_annotationDesktop(), true) ?? 0) > 0 || (_placeholderWorkspace?.ZoneHistoryOrder(true) ?? 0) > 0,
            HasSelectedAnnotations: Selection.Ids.Any(id => id.Kind == CanvasItemKind.Annotation) || selected != null,
            AnimateFeedback: !_appConfig.ReduceStartupMotion && !_appConfig.LowQualityMode,
            CanCopy: Selection.Ids.Any(id => id.Kind == CanvasItemKind.Annotation) || selected != null,
            CanCut: Selection.Ids.Any(id => id.Kind == CanvasItemKind.Annotation) || selected != null,
            CanPaste: true,
            Routing: selected is { Kind: AnnotationKind.Arrow } connector
                ? connector.Routing
                : _connectionTool?.DefaultRouting ?? ConnectorRouting.Curved);
    }

    internal void ChangeConnectorRouting(ConnectorRouting routing)
    {
        CancelInteraction();
        var focused = SelectedDockAnnotation();
        var targets = DockStyleTargets();
        if (targets.Length == 0 && focused is { } only) targets = [only.Id];
        try { _annotationTool?.SetRouting(routing, targets); }
        catch (ArgumentException ex) { _annotationError = ex.Message; }
        if (focused is not { Kind: AnnotationKind.Arrow } && _annotationTool?.Mode == AnnotationMode.Arrow && _connectionTool != null)
            _connectionTool.DefaultRouting = routing;
        RefreshToolPreview(); FocusOverview();
    }

    /// <summary>Adopts the focused connector's color, width and routing for every new connector.</summary>
    internal void UseSelectedConnectorAsDefault()
    {
        if (SelectedDockAnnotation() is not { Kind: AnnotationKind.Arrow } connector) return;
        CancelInteraction();
        try
        {
            _annotationTool?.SetConnectorDefault(connector.Color, connector.Stroke, connector.Routing);
            if (_connectionTool != null)
            {
                _connectionTool.DefaultColor = connector.Color;
                _connectionTool.DefaultStroke = connector.Stroke;
                _connectionTool.DefaultRouting = connector.Routing;
            }
        }
        catch (ArgumentException ex) { _annotationError = ex.Message; }
        RefreshToolPreview(); FocusOverview();
    }

    private void ToggleControlsPopup(OverviewOverlay pass)
    {
        if (_disposed || CurrentMode != OverviewMode.Zooming || IsStartupIntroActive || _composerWaitingForBrowser)
        {
            HideAnnotationUi();
            return;
        }
        if (_controlsPopup?.IsDisposed == true) _controlsPopup = null;
        if (_controlsPopup == null)
        {
            _controlsPopup = new() { ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar };
            _controlsPopup.ClosedRequested += () => { _controlsPopup.Hide(); FocusOverview(); };
            _controlsPopup.KeyDown += (_, e) => HandleKeyDown(pass, e);
        }
        if (_controlsPopup.Visible)
        {
            _controlsPopup.Hide();
            FocusOverview();
        }
        else
        {
            _controlsPopup.Show(pass);
            var area = pass.Screen.WorkingArea;
            _controlsPopup.Location = new Point(Math.Max(area.Left, area.Right - _controlsPopup.Width - 16), area.Top + 50);
            _controlsPopup.Activate();
        }
    }
        internal void ChangeAnnotationStyle(string color,double stroke)
    {
        CancelInteraction();
        try { _annotationTool?.SetStyle(color,stroke,DockStyleTargets()); }
        catch(ArgumentException ex) { _annotationError=ex.Message; }
        // In Arrow creation mode nothing is selected, so the shelf configures the next connector too.
        if (SelectedDockAnnotation() == null && _annotationTool?.Mode == AnnotationMode.Arrow && _connectionTool != null)
        {
            _connectionTool.DefaultColor = color;
            _connectionTool.DefaultStroke = stroke;
        }
        RefreshToolPreview(); FocusOverview();
    }
    internal void ChangeAnnotationFontSize(double fontSize)
    {
        CancelInteraction();
        try { _annotationTool?.SetFontSize(fontSize,DockStyleTargets()); }
        catch(ArgumentException ex) { _annotationError=ex.Message; }
        RefreshToolPreview(); FocusOverview();
    }
    internal void ChangeAnnotationTextStyle(AnnotationTextAlign? align=null,AnnotationTextEmphasis? emphasis=null,AnnotationCardFill? fill=null)
    {
        CancelInteraction();
        try { _annotationTool?.SetTextStyle(align,emphasis,fill,DockStyleTargets()); }
        catch(ArgumentException ex) { _annotationError=ex.Message; }
        RefreshToolPreview(); FocusOverview();
    }
    private bool DeleteAnnotationsWithDissolution(Guid desktop, IReadOnlyCollection<Guid> ids)
    {
        if (_annotationDocument == null) return false;
        var before = _annotationDocument.Items.Where(i => i.DesktopId == desktop && !HiddenByPlugDocking(i)).ToArray();
        if (!_annotationDocument.DeleteWithConnectors(desktop, ids)) return false;
        var remaining = _annotationDocument.Items.Where(i => i.DesktopId == desktop).Select(i => i.Id).ToHashSet();
        SpawnDissolution(before.Where(i => !remaining.Contains(i.Id)));
        return true;
    }

    private void SpawnDissolution(IEnumerable<CanvasAnnotation> items)
    {
        if (_dissolutionLayer == null) return;
        bool spawned = false;
        foreach (var item in items)
            if (item.DesktopId == _annotationDesktop())
                spawned |= _dissolutionLayer.Spawn(item.Bounds, item.Color, item.Kind != AnnotationKind.Arrow);
        if (spawned && CurrentMode != OverviewMode.Hidden) ReconcileVisuals();
    }

    private void DeleteAnnotation()
    {
        CancelInteraction();
        var selectedAnnotations = Selection.Ids.Where(id => id.Kind == CanvasItemKind.Annotation).Select(id => id.Id).ToArray();
        if (selectedAnnotations.Length > 0 && _annotationDocument != null)
        {
            DeleteAnnotationsWithDissolution(_annotationDesktop(), _annotationDocument.Items
                .Where(item => item.AgentTaskId.Length == 0 && selectedAnnotations.Contains(item.Id) && !HiddenByPlugDocking(item)).Select(item => item.Id).ToArray());
            Selection.Replace(Selection.Ids.Where(id => id.Kind != CanvasItemKind.Annotation));
        }
        else
        {
            if (_annotationTool?.Selected is { } single) { DeleteAnnotationsWithDissolution(single.DesktopId, [single.Id]); _annotationTool.ClearSelection(); }
            else _annotationTool?.Delete();
        }
        CleanOrphanedArrows();
        RefreshToolPreview(); FocusOverview();
    }
    private void AnnotationHistory(bool redo)
    {
        CancelInteraction();
        if (!ReplayCanvasHistory(redo)) _annotationError=_placeholderWorkspace?.Status??"No matching undo step is available. The group may have changed.";
        RefreshZoneLayout(); RefreshToolPreview(); FocusOverview();
    }
    private bool HandleAnnotationKey(KeyEventArgs e)
    {
        if(_annotationEditor!=null || _shapeEditor!=null || _composerWindow!=null) return true;
        if (e.Control && !e.Alt && !e.Shift)
        {
            if (e.KeyCode == Keys.C) { CopySelectedAnnotations(); e.Handled = true; e.SuppressKeyPress = true; return true; }
            if (e.KeyCode == Keys.X) { CutSelectedAnnotations(); e.Handled = true; e.SuppressKeyPress = true; return true; }
            if (e.KeyCode == Keys.V) { PasteAnnotations(); e.Handled = true; e.SuppressKeyPress = true; return true; }
        }
        if(_annotationTool==null || _annotationTool.Mode is AnnotationMode.Navigate or AnnotationMode.Select)
        {
            if(e.Control && !e.Alt && (e.KeyCode==Keys.Z || e.KeyCode==Keys.Y)) { AnnotationHistory(e.KeyCode==Keys.Y || e.Shift); e.Handled=true; e.SuppressKeyPress=true; return true; }
            if((e.KeyCode==Keys.Delete || e.KeyCode==Keys.Back) && (Selection.Ids.Count > 0 || _annotationTool?.Selected != null)) { DeleteAnnotation(); e.Handled=true; e.SuppressKeyPress=true; return true; }
            if(e.KeyCode==Keys.Enter && _annotationTool?.Selected is { } item)
            {
                if (item.Kind == AnnotationKind.Text) { QueueAnnotationTextEdit(item); e.Handled=true; e.SuppressKeyPress=true; return true; }
                if (item.Kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse) { QueueAnnotationShapeEdit(item); e.Handled=true; e.SuppressKeyPress=true; return true; }
            }
            return false;
        }
        if(e.Control && !e.Alt && (e.KeyCode==Keys.Z || e.KeyCode==Keys.Y)) AnnotationHistory(e.KeyCode==Keys.Y || e.Shift);
        else if(e.KeyCode==Keys.Delete || e.KeyCode==Keys.Back) DeleteAnnotation();
        else if(e.KeyCode==Keys.Enter && _annotationTool.Selected is { } item) { if (item.Kind == AnnotationKind.Text) QueueAnnotationTextEdit(item); else if (item.Kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse) QueueAnnotationShapeEdit(item); }
        else
        {
            e.Handled=true; e.SuppressKeyPress=true; return true;
        }
        e.Handled=true; e.SuppressKeyPress=true; return true;
    }
    private void QueueAnnotationTextEdit(CanvasAnnotation item) => QueueAnnotationTextEdit(item,null);

    private void QueueAnnotationTextEdit(CanvasAnnotation item,Point? screenPoint)
    {
        if(_passes.Count==0) return;
        long generation=++_annotationEditGeneration;
        _passes[0].BeginInvoke((Action)(()=>
        {
            if(_disposed || generation!=_annotationEditGeneration || item.DesktopId!=_annotationDesktop() || CurrentMode!=OverviewMode.Zooming) return;
            OpenAnnotationTextEdit(item,screenPoint);
        }));
    }
    private void OpenAnnotationTextEdit(CanvasAnnotation item, Point? screenPoint, DockedTrayEdit? docked = null, CanvasPoint? dockedClick = null)
    {
        var placement = docked == null ? null : DockedEditorPlacement(docked, dockedClick);
        if (docked == null ? HiddenByPlugDocking(item) : placement == null) return;
        CancelAnnotationEdit();
        if (docked == null)
        {
            if (_annotationDocument!.Items.Any(a => a.Id == item.Id)) Selection.Replace([new(CanvasItemKind.Annotation, item.Id)]);
            _annotationTool?.SetMode(AnnotationMode.Select);
            _annotationTool?.Select(item.Id);
        }
        _dockedTrayEdit = docked;
        var point = new Point((int)Math.Round((item.Bounds.X - _camera.X) * _camera.Zoom),
            (int)Math.Round((item.Bounds.Y - _camera.Y) * _camera.Zoom));
        var projected = new System.Windows.Rect(point.X,point.Y,item.Bounds.Width*_camera.Zoom,item.Bounds.Height*_camera.Zoom);
        var clickedPass = screenPoint is {} click ? _passes.FirstOrDefault(p => p.Screen.Bounds.Contains(click)) : null;
        var pass = docked?.Pass ?? clickedPass ?? _passes.OrderByDescending(p =>
        {
            var screen = p.Screen.WorkingArea;
            var intersection = System.Windows.Rect.Intersect(projected,new System.Windows.Rect(screen.X,screen.Y,screen.Width,screen.Height));
            return intersection.IsEmpty ? 0 : intersection.Width*intersection.Height;
        }).First();
        var bootOptions = new DictationBootOptions(
            _appConfig.DictationAutoStart,
            _appConfig.DictationLaunchCommand,
            _appConfig.DictationWorkingDirectory,
            _appConfig.DictationBootTimeoutSeconds);
        var editor = new AnnotationTextEditor(
            item,
            dictationServerUrl: _appConfig.DictationServerUrl,
            dictationBootOptions: bootOptions,
            dictationBootstrapper: ProcessServerBootstrapper.Instance)
        {
            ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar
        };
        _annotationEditor = editor;
        double dpi = pass.DeviceDpi / 96.0;
        var area = pass.Screen.Bounds;
        var view = placement?.View ?? new CanvasViewTransform(_camera.X, _camera.Y, _camera.Zoom,
            new(area.X, area.Y, area.Width, area.Height), dpi, dpi);
        editor.SetPlacement(view, pass.Screen.WorkingArea, placement?.Anchor);
        editor.Finished += save =>
        {
            if (_annotationEditor != editor) return;
            bool focus = editor.ReturnFocusOnFinish;
            if (docked != null)
            {
                if (save && _dockedTrayEdit == docked && DockedEditorPlacement(docked) != null)
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(editor.Editor.Text))
                            _annotationDocument!.DeleteWithConnectors(item.DesktopId, [item.Id]);
                        else
                        {
                            // The editor fits its original free bounds. Its tray anchor is only a projection.
                            var edited = editor.CurrentItem;
                            _annotationDocument!.Update(edited);
                        }
                    }
                    catch (ArgumentException ex) { _annotationError = ex.Message; editor.RejectCompletion(ex.Message); return; }
                }
            }
            else if (save && item.DesktopId == _annotationDesktop() && !HiddenByPlugDocking(item))
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(editor.Editor.Text))
                    {
                        if (item.Kind != AnnotationKind.Arrow)
                        {
                            DeleteAnnotationsWithDissolution(item.DesktopId, [item.Id]);
                            Selection.Clear(); _annotationTool?.ClearSelection();
                        }
                        else
                        {
                            _annotationDocument!.Put(editor.CurrentItem with { Text = "" });
                            Selection.Replace([new(CanvasItemKind.Annotation, item.Id)]); _annotationTool?.Select(item.Id);
                        }
                    }
                    else
                    {
                        _annotationDocument!.Put(editor.CurrentItem);
                        Selection.Replace([new(CanvasItemKind.Annotation, item.Id)]); _annotationTool?.Select(item.Id);
                    }
                }
                catch (ArgumentException ex) { _annotationError = ex.Message; editor.RejectCompletion(ex.Message); return; }
            }
            CancelAnnotationEdit(); RefreshToolPreview();
            if (focus) FocusOverview();
        };
        RefreshToolPreview();
        editor.Show(pass); editor.Activate();
    }

    internal void QueueAnnotationShapeEdit(CanvasAnnotation item)
    {
        if(_passes.Count==0) return;
        long generation=++_annotationEditGeneration;
        _passes[0].BeginInvoke((Action)(()=>
        {
            if(_disposed || generation!=_annotationEditGeneration || item.DesktopId!=_annotationDesktop() || CurrentMode!=OverviewMode.Zooming) return;
            OpenAnnotationShapeEdit(item);
        }));
    }
    private void OpenAnnotationShapeEdit(CanvasAnnotation item)
    {
        if (HiddenByPlugDocking(item)) return;
        CancelAnnotationEdit();
        if (_annotationDocument!.Items.Any(a=>a.Id==item.Id)) Selection.Replace([new(CanvasItemKind.Annotation,item.Id)]);
        _annotationTool?.Select(item.Id);
        var point=new Point((int)Math.Round((item.Bounds.X-_camera.X)*_camera.Zoom),(int)Math.Round((item.Bounds.Y-_camera.Y)*_camera.Zoom));
        var pass=_passes.FirstOrDefault(p=>p.Screen.Bounds.Contains(point))??_passes[0];
        var editor=new AnnotationShapeEditor(item, _annotationDocument, _annotationDesktop()) { ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar };
        _shapeEditor=editor;
        var area=pass.Screen.WorkingArea;
        editor.Location=new Point(Math.Clamp(point.X,area.Left,Math.Max(area.Left,area.Right-editor.Width)),Math.Clamp(point.Y,area.Top,Math.Max(area.Top,area.Bottom-editor.Height)));
        editor.Finished+=result=>
        {
            if(_shapeEditor!=editor) return;
            if(result.Delete)
            {
                DeleteAnnotationsWithDissolution(item.DesktopId, [item.Id]);
                Selection.Clear(); _annotationTool?.ClearSelection();
            }
            else if(result.Save && item.DesktopId==_annotationDesktop())
            {
                try
                {
                    _annotationDocument!.Update(result.UpdatedItem, result.ZOrder);
                    Selection.Replace([new(CanvasItemKind.Annotation,item.Id)]);
                    _annotationTool?.Select(item.Id);
                }
                catch(ArgumentException ex) { MessageBox.Show(editor,ex.Message,"Shape editor"); return; }
            }
            CancelAnnotationEdit(); RefreshToolPreview(); FocusOverview();
        };
        editor.Show(pass); editor.Activate();
    }
    private bool CancelAnnotationEdit()
    {
        ++_annotationEditGeneration;
        _dockedTrayEdit = null;
        bool canceled = false;
        if(_annotationEditor is {} editor) { _annotationEditor=null; editor.Dispose(); canceled=true; }
        if(_shapeEditor is {} shapeEditor) { _shapeEditor=null; shapeEditor.Dispose(); canceled=true; }
        return canceled;
    }
    internal void CleanOrphanedArrows()
    {
        // Without the workspace there are no card items to check against, so every card
        // connector would look orphaned. Waiting for the workspace is always the safe answer.
        if (_annotationDocument == null || _placeholderWorkspace == null) return;
        var validIds = SelectionItems().Select(i => i.Key.Id).ToHashSet();
        validIds.UnionWith(_annotationDocument.Items.Where(a => a.DesktopId == _annotationDesktop()
            && _annotationDocument.IsDocked(a.Id)).Select(a => a.Id));
        var currentDesktop = _annotationDesktop();
        var arrows = _annotationDocument.Items
            .Where(a => a.DesktopId == currentDesktop && a.Kind == AnnotationKind.Arrow)
            .ToList();
        if (arrows.Count == 0) return;

        var detached = new List<CanvasAnnotation>();
        var orphaned = new List<Guid>();
        foreach (var arrow in arrows)
        {
            bool sourceInvalid = arrow.SourceId.HasValue && !validIds.Contains(arrow.SourceId.Value);
            bool targetInvalid = arrow.TargetId.HasValue && !validIds.Contains(arrow.TargetId.Value);
            if (!sourceInvalid && !targetInvalid) continue;
            // A live window has no durable identity after a restart. Keep the user's arrow
            // and its shape instead of deleting the connector along with the window.
            var kept = arrow;
            if (sourceInvalid && arrow.SourceEphemeral) { kept = kept with { SourceId = null, SourcePort = ConnectionPort.Auto, SourceEphemeral = false }; sourceInvalid = false; }
            if (targetInvalid && arrow.TargetEphemeral) { kept = kept with { TargetId = null, TargetPort = ConnectionPort.Auto, TargetEphemeral = false }; targetInvalid = false; }
            if (sourceInvalid || targetInvalid) orphaned.Add(arrow.Id);
            else detached.Add(kept);
        }
        if (detached.Count == 0 && orphaned.Count == 0) return;
        // Losing a window is not an edit: the detach follows from it and must not leave
        // phantom entries on the undo stack that the user never made.
        if (detached.Count > 0)
        {
            _reconcilingArrows = true;
            try { _annotationDocument.ApplyDerivedChange(currentDesktop, detached); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            finally { _reconcilingArrows = false; }
        }
        // A connector to a deleted note or card is gone for good, so that stays undoable.
        foreach (var id in orphaned) _annotationDocument.Delete(currentDesktop, id);
        _annotationStore?.Save();
    }

    private CanvasAnnotation ResolveArrowEndpoint(CanvasAnnotation arrow, bool sourceEndpoint, double zoom)
        => ConnectionRetarget.Resolve(arrow, sourceEndpoint, sourceEndpoint ? arrow.A : arrow.B, SelectionItems(), zoom);

    internal void ReconcileConnectedArrows()
    {
        if (_annotationDocument == null || _reconcilingArrows) return;
        var currentDesktop = _annotationDesktop();
        var connectedArrows = _annotationDocument.Items
            .Where(a => a.DesktopId == currentDesktop && a.Kind == AnnotationKind.Arrow && !HiddenByPlugDocking(a) && (a.SourceId.HasValue || a.TargetId.HasValue))
            .ToList();
        if (connectedArrows.Count == 0) return;

        var boundsById = new Dictionary<Guid, CanvasRect>();
        foreach (var item in SelectionItems())
        {
            boundsById[item.Key.Id] = item.Bounds;
        }

        var updated = new List<CanvasAnnotation>();
        foreach (var arrow in connectedArrows)
        {
            CanvasRect srcBounds = default;
            bool hasSrc = arrow.SourceId.HasValue && boundsById.TryGetValue(arrow.SourceId.Value, out srcBounds);
            CanvasRect tgtBounds = default;
            bool hasTgt = arrow.TargetId.HasValue && boundsById.TryGetValue(arrow.TargetId.Value, out tgtBounds);
            if (!hasSrc && !hasTgt) continue;

            CanvasPoint newA, newB;
            if (hasSrc && hasTgt)
            {
                (newA, newB) = AnnotationGeometry.ComputePortAnchors(srcBounds, arrow.SourcePort, tgtBounds, arrow.TargetPort);
            }
            else if (hasSrc)
            {
                (newA, _) = AnnotationGeometry.ComputePortAnchors(srcBounds, arrow.SourcePort, new CanvasRect(arrow.B.X, arrow.B.Y, 0, 0), ConnectionPort.Auto);
                newB = arrow.B;
            }
            else
            {
                (_, newB) = AnnotationGeometry.ComputePortAnchors(new CanvasRect(arrow.A.X, arrow.A.Y, 0, 0), ConnectionPort.Auto, tgtBounds, arrow.TargetPort);
                newA = arrow.A;
            }

            if (Math.Abs(newA.X - arrow.A.X) > 0.5 || Math.Abs(newA.Y - arrow.A.Y) > 0.5 ||
                Math.Abs(newB.X - arrow.B.X) > 0.5 || Math.Abs(newB.Y - arrow.B.Y) > 0.5)
            {
                updated.Add(arrow with { A = newA, B = newB });
            }
        }

        if (updated.Count == 0) return;
        // A consequence of the edit it follows, so it adds no history step of its own; the
        // change it raises is ignored by the reentrancy guard, keeping undo to one step.
        _reconcilingArrows = true;
        try { _annotationDocument.ApplyDerivedChange(currentDesktop, updated); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        { /* Degenerate connector geometry keeps its last valid anchors. */ }
        finally { _reconcilingArrows = false; }
        _annotationStore?.Save();
    }

    internal void ExportCurrentWorkflowToClipboard(Guid? contextEntityId = null)
    {
        if (_placeholderWorkspace == null || _annotationDocument == null) return;
        var desktop = _annotationDesktop();
        Guid? targetZoneId = null;

        if (contextEntityId.HasValue)
        {
            var zone = _placeholderWorkspace.Document.Zones.FirstOrDefault(z => z.DesktopId == desktop && (z.Id == contextEntityId.Value || z.ItemIds.Contains(contextEntityId.Value)));
            if (zone != null) targetZoneId = zone.Id;
        }
        else
        {
            var selectedZone = Selection.Ids.FirstOrDefault(id => id.Kind == CanvasItemKind.Project);
            if (selectedZone != default)
            {
                targetZoneId = selectedZone.Id;
            }
            else
            {
                var selectedWindow = Selection.Ids.FirstOrDefault(id => id.Kind == CanvasItemKind.Window);
                if (selectedWindow != default)
                {
                    var zone = _placeholderWorkspace.Document.Zones.FirstOrDefault(z => z.DesktopId == desktop && z.ItemIds.Contains(selectedWindow.Id));
                    if (zone != null) targetZoneId = zone.Id;
                }
            }
        }

        var workflowService = new WorkflowService(_placeholderWorkspace, _annotationDocument, _annotationStore);
        string json = workflowService.ExportWorkflowJson(desktop, targetZoneId);
        try
        {
            Clipboard.SetText(json);
            _annotationError = null;
        }
        catch (Exception ex)
        {
            _annotationError = $"Could not copy workflow JSON to clipboard: {ex.Message}";
        }
    }

    internal void ShowImportWorkflowDialog()
    {
        if (_placeholderWorkspace == null || _annotationDocument == null) return;
        var desktop = _annotationDesktop();
        var center = _camera.WorldFromVirtual(_screens.PrimaryWorkingArea.X + _screens.PrimaryWorkingArea.Width / 2, _screens.PrimaryWorkingArea.Y + _screens.PrimaryWorkingArea.Height / 2);
        var origin = new CanvasPoint(center.x - 400, center.y - 300);

        string? jsonToImport = null;

        try
        {
            if (Clipboard.ContainsText())
            {
                string clip = Clipboard.GetText();
                if (clip.Contains("nodes", StringComparison.OrdinalIgnoreCase) || clip.Contains("windows", StringComparison.OrdinalIgnoreCase))
                {
                    var choice = MessageBox.Show(
                        "Found workflow data on the clipboard. Do you want to import from clipboard?\n\n(Choose 'No' to pick a .json file instead)",
                        "Import Workflow",
                        MessageBoxButtons.YesNoCancel,
                        MessageBoxIcon.Question);

                    if (choice == DialogResult.Yes) jsonToImport = clip;
                    else if (choice == DialogResult.Cancel) return;
                }
            }
        }
        catch { }

        if (jsonToImport == null)
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Import Canvas Workflow",
                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                RestoreDirectory = true
            };
            if (dialog.ShowDialog() != DialogResult.OK) return;
            try
            {
                jsonToImport = File.ReadAllText(dialog.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not read workflow file: {ex.Message}", "Import Workflow", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
        }

        var workflowService = new WorkflowService(_placeholderWorkspace, _annotationDocument, _annotationStore);
        bool success = workflowService.ImportWorkflowJson(desktop, jsonToImport, origin);
        if (success)
        {
            RefreshZoneLayout();
            RefreshOverviewWindows();
            ReconcileVisuals();
            MessageBox.Show("Workflow imported successfully.", "Canvas Workflows", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            MessageBox.Show("The provided data is not a valid Canvas workflow JSON.", "Import Workflow", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void DisposeAnnotations()
    {
        _fullOutputWindow?.Close();
        CancelCanvasComposer();
        CancelAnnotationEdit();
        _wm.WindowRemoving-=OnSelectionWindowRemoving;
        if (_annotationDesktopState != null) _annotationDesktopState.AfterStateLoaded -= OnAnnotationDesktopChanged;
        if(_annotationDesktops!=null) _annotationDesktops.DesktopChanged-=OnAnnotationDesktopChanged;
        if(_annotationDocument!=null) _annotationDocument.Changed-=OnAnnotationsChanged;
        _unifiedDock?.Dispose(); _unifiedDock=null;
        _controlsPopup?.Dispose(); _controlsPopup=null;
        _dissolutionLayer?.Clear();
        AfterModeChanged -= OnTeamTelemetryModeChanged;
        DisposeMissionControl();
        DisposeAgentSessions();
        DisposeGuidian();
        _telemetryProvider?.Dispose(); _telemetryProvider=null; _teamPods=null;
    }

    internal bool PrepareForUpdate(out string? message)
    {
        message = null;
        if (_annotationEditor != null || _shapeEditor != null || _composerWindow != null)
        { message = "Finish or cancel the open note or AI proposal before restarting to update."; return false; }
        CancelInteraction();
        if (_annotationStore?.Save() == false)
        { message = _annotationStore.Status ?? "Canvas notes could not be saved. The update will wait."; return false; }
        return true;
    }

}

internal sealed class OverviewAnnotationToolRouter(AnnotationCanvasTool annotations, ZoneCanvasTool zones, CanvasSelectionTool selection, ConnectionCanvasTool connections, Action annotationCompleted) : ICanvasTool
{
    private ICanvasTool? _owner;
    public bool HasPendingInteraction=>annotations.HasPendingInteraction || zones.HasPendingInteraction || selection.HasPendingInteraction || connections.HasPendingInteraction;
    public bool PointerDown(CanvasPointer p)
    {
        bool Begin(ICanvasTool tool) { if (!tool.PointerDown(p)) return false; _owner=tool; return true; }
        if (annotations.Mode is not (AnnotationMode.Navigate or AnnotationMode.Select)) return Begin(annotations);
        // Press ownership lives in CanvasPointerRouting so the port-dot-before-note-handle
        // rule is covered by tests instead of only by this router.
        return Begin(CanvasPointerRouting.Select(annotations.Mode, p.Modifiers.HasFlag(CanvasModifiers.Control),
            () => connections.FindHandleAt(p) != null, () => annotations.HasHandleAt(p), () => zones.IsBoundaryGesture(p)) switch
        {
            CanvasPointerOwner.ConnectionTool => connections,
            CanvasPointerOwner.AnnotationTool => annotations,
            CanvasPointerOwner.ZoneTool => zones,
            _ => selection
        });
    }
    public void PointerMove(CanvasPointer p)
    {
        if (_owner != null) _owner.PointerMove(p);
        else connections.UpdateHover(p);
    }
    public void PointerUp(CanvasPointer p) { var owner=_owner; _owner=null; owner?.PointerUp(p); if (ReferenceEquals(owner,annotations)) annotationCompleted(); }
    public void Cancel() { _owner=null; annotations.Cancel(); zones.Cancel(); selection.Cancel(); connections.Cancel(); }
    public CanvasCursor CursorAt(CanvasPointer p)
    {
        if (connections.HasPendingInteraction) return CanvasCursor.Crosshair;
        if (annotations.Mode is not (AnnotationMode.Navigate or AnnotationMode.Select)) return annotations.CursorAt(p);
        CanvasCursor? zoneCursor = null;
        // Evaluated at most once, and only when no handle claims the pointer, so the tested
        // precedence in CanvasPointerRouting also decides which cursor is shown.
        CanvasCursor Zone() => zoneCursor ??= zones.CursorAt(p);
        return CanvasPointerRouting.Select(annotations.Mode, p.Modifiers.HasFlag(CanvasModifiers.Control),
            () => connections.FindHandleAt(p) != null, () => annotations.HasHandleAt(p), () => Zone() != CanvasCursor.Default) switch
        {
            CanvasPointerOwner.ConnectionTool => CanvasCursor.Crosshair,
            CanvasPointerOwner.AnnotationTool => annotations.CursorAt(p),
            CanvasPointerOwner.ZoneTool => Zone(),
            _ => selection.CursorAt(p)
        };
    }

}
