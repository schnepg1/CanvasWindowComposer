using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

internal sealed partial class OverviewManager
{
    private AgentSessionsDrawerWindow? _agentSessionsDrawer;
    private System.Windows.Forms.Timer? _agentSessionsTimer;
    private CancellationTokenSource? _agentSessionsRequest;
    private bool _agentSessionsAttached;
    private IReadOnlyList<HerdrSessions.Terminal> _listedAgentSessions = [];
    private Window? _agentNameDialog;

    internal AgentSessionsDrawerWindow? AgentSessionsDrawer => _agentSessionsDrawer;

    private bool ReduceAgentSessionsMotion
        => _appConfig.ReduceStartupMotion || !System.Windows.SystemParameters.ClientAreaAnimation;

    private void AttachAgentSessions()
    {
        if (_agentSessionsAttached) return;
        _agentSessionsAttached = true;
        AfterModeChanged += OnAgentSessionsModeChanged;
        _agentSessionsTimer = new() { Interval = 8000 };
        // Every refresh costs an hc.exe round trip, so the poll only runs while the drawer is
        // unfolded. Opening the drawer already requests an immediate refresh.
        _agentSessionsTimer.Tick += (_, _) =>
        {
            if (_agentSessionsDrawer?.State.IsOpen == true) RefreshAgentSessions();
        };
    }

    private void OnAgentSessionsModeChanged(OverviewMode from, OverviewMode to)
    {
        if (to == OverviewMode.Zooming)
        {
            _agentSessionsTimer?.Start();
            if (_agentSessionsDrawer == null) return;
            _agentSessionsDrawer.Present(true, _screens.PrimaryWorkingArea, ReduceAgentSessionsMotion);
            RefreshAgentSessions();
        }
        else
        {
            _agentSessionsTimer?.Stop();
            _agentSessionsDrawer?.Present(false, _screens.PrimaryWorkingArea, true);
        }
    }

    /// <summary>Dock entry point: opens the sessions drawer, or folds it when already open.</summary>
    internal void ToggleAgentSessions()
    {
        if (_disposed || CurrentMode != OverviewMode.Zooming || _annotationDocument == null) return;
        var drawer = EnsureAgentSessionsDrawer();
        if (drawer.State.IsOpen)
        {
            drawer.ClosePeek();
            FocusOverview();
            return;
        }
        drawer.Present(true, _screens.PrimaryWorkingArea, ReduceAgentSessionsMotion);
        drawer.Toggle();
        FocusOverview();
    }

    private AgentSessionsDrawerWindow EnsureAgentSessionsDrawer()
    {
        if (_agentSessionsDrawer == null)
        {
            _agentSessionsDrawer = new(_screens.PrimaryWorkingArea)
            {
                ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar
            };
            _agentSessionsDrawer.Panel.FlyRequested += id => FlyToAgentSession(id);
            var drawer = _agentSessionsDrawer;
            drawer.Panel.RenameRequested += id => PromptRenameAgentCard(id, new WindowInteropHelper(drawer).Handle);
            _agentSessionsDrawer.Panel.RefreshRequested += RefreshAgentSessions;
            _agentSessionsDrawer.RefreshRequested += RefreshAgentSessions;
        }
        _agentSessionsDrawer.SetCanvasOwner(CanvasPanelOwner);
        return _agentSessionsDrawer;
    }

    /// <summary>
    /// Requests a live session listing. Callable from the UI thread at any time; failures are
    /// reported inside the drawer instead of escaping as an unhandled dispatcher exception.
    /// </summary>
    internal void RefreshAgentSessions()
    {
        try
        {
            _ = RefreshAgentSessionsAsync();
        }
        catch (Exception ex)
        {
            // The synchronous part of the refresh must never reach the dispatcher either.
            TrayApp.Log("Agent sessions refresh failed: " + ex);
        }
    }

    internal async Task RefreshAgentSessionsAsync()
    {
        if (_disposed || _annotationDocument == null || _agentSessionsRequest != null) return;
        var drawer = _agentSessionsDrawer;
        if (drawer == null) return;

        using var request = new CancellationTokenSource();
        _agentSessionsRequest = request;
        try
        {
            PostAgentSessions(drawer, null, "Reading Herdr sessions\u2026", ReduceAgentSessionsMotion);
            var sessions = await HerdrSessions.ListSessions(request.Token);
            if (_disposed || request.IsCancellationRequested) return;
            var directory = AgentSessionDirectoryBuilder.Build(
                sessions, _annotationDesktop(), LocateAgentSessionCard, ListAgentCards);
            _listedAgentSessions = sessions;
            string? status = directory.OrphanedCount == 0 ? null
                : directory.OrphanedCount == 1
                    ? "1 session lost its agent card and cannot fly there."
                    : $"{directory.OrphanedCount} sessions lost their agent cards and cannot fly there.";
            PostAgentSessions(drawer, directory, status, ReduceAgentSessionsMotion);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // This continuation runs on the dispatcher: an unexpected Herdr payload, a torn
            // down window or a disposed transport would otherwise terminate the process.
            TrayApp.Log("Agent sessions refresh failed: " + ex);
            if (_disposed || request.IsCancellationRequested) return;
            _listedAgentSessions = [];
            PostAgentSessions(drawer, CardsWithoutSessions(),
                "Herdr sessions are unavailable: " + ex.Message, reduceMotion: true);
        }
        finally
        {
            if (ReferenceEquals(_agentSessionsRequest, request)) _agentSessionsRequest = null;
        }
    }

    /// <summary>Applies drawer content on the dispatcher that owns the panel.</summary>
    private void PostAgentSessions(AgentSessionsDrawerWindow drawer, AgentSessionDirectory? directory, string? status,
        bool reduceMotion)
    {
        void Apply()
        {
            if (_disposed || !ReferenceEquals(_agentSessionsDrawer, drawer)) return;
            if (directory == null) drawer.Panel.SetStatus(status);
            else drawer.Panel.Update(directory, status, reduceMotion);
            drawer.Present(CurrentMode == OverviewMode.Zooming, _screens.PrimaryWorkingArea, reduceMotion);
        }

        if (drawer.Panel.Dispatcher.CheckAccess()) Apply();
        else drawer.Panel.Dispatcher.BeginInvoke((Action)Apply);
    }

    /// <summary>Refreshes the drawer after an action that changed live agent sessions.</summary>
    private void NotifyAgentSessionsChanged()
    {
        if (_agentSessionsDrawer != null) RefreshAgentSessions();
    }

    private void PromptRenameAgentCard(Guid cardId, IntPtr owner)
    {
        if (_disposed || _agentNameDialog != null || LocateAgentSessionCard(cardId) is not { } card) return;

        var dialog = WorkspaceInteractionDialogs.CreateNameDialog(owner, "Rename agent", "Agent name",
            "Leave the name blank to restore the card’s default title.", card.Title,
            AnnotationDocument.MaximumAgentNameLength, name =>
            {
                if (!_disposed && name.Trim() != card.Title) RenameAgentCard(cardId, name);
            });
        _agentNameDialog = dialog;
        const string layer = "AgentNameDialog";
        _layerCoordinator.Register(CanvasLayerTier.ModalDialogs, layer,
            () => CanvasZOrder.PlaceAtCeiling(new WindowInteropHelper(dialog).Handle, ShouldClampCanvasPanelsBelowTaskbar),
            () => dialog.IsVisible);
        dialog.Loaded += (_, _) => _layerCoordinator.RaiseAbove(CanvasLayerTier.ContextPopups);
        try { dialog.ShowDialog(); }
        finally
        {
            _layerCoordinator.Unregister(layer);
            _agentNameDialog = null;
        }
    }

    internal bool RenameAgentCard(Guid cardId, string name)
        => !_disposed && _agentCardController.RenameAgentCard(cardId, name);

    private void UpdateAgentSessionCards()
    {
        if (_agentSessionsDrawer is not { State.IsOpen: true } drawer) return;
        var directory = AgentSessionDirectoryBuilder.Build(
            _listedAgentSessions, _annotationDesktop(), LocateAgentSessionCard, ListAgentCards);
        drawer.Panel.UpdateDirectory(directory, ReduceAgentSessionsMotion);
    }

    private AgentSessionCardLocation? LocateAgentSessionCard(Guid cardId)
    {
        var item = _annotationDocument?.Items.FirstOrDefault(candidate =>
            candidate.Id == cardId && MissionAgentCard.IsCard(candidate));
        if (item == null) return null;
        var card = new MissionAgentCard(item);
        return new(cardId, card.Name, item.DesktopId, item.Bounds, item.InInventory, item.AgentWorkingFolder);
    }

    /// <summary>
    /// Agent cards are the definition of an agent, so every one is listed even while it has no live
    /// session. The project folder comes from the card's explicit setting or the zone it sits in.
    /// </summary>
    private IReadOnlyList<AgentSessionCardLocation> ListAgentCards()
    {
        if (_annotationDocument == null) return [];
        var zones = _placeholderWorkspace?.Document.Zones ?? [];
        var cards = new List<AgentSessionCardLocation>();
        foreach (var item in _annotationDocument.Items)
        {
            if (!MissionAgentCard.IsCard(item)) continue;
            var project = AgentCardContext.ProjectAt(zones, item);
            string? folder = string.IsNullOrWhiteSpace(item.AgentWorkingFolder)
                ? project?.ProjectFolderPath
                : item.AgentWorkingFolder;
            cards.Add(new(item.Id, new MissionAgentCard(item).Name, item.DesktopId, item.Bounds,
                item.InInventory, folder, item.AgentRole,
                AgentTemplateStore.ResolveDockedNoteText(
                    item.Id, AgentPlugKind.Role, item.AgentPlugs?.Slots, _annotationDocument)));
        }
        return cards;
    }

    /// <summary>Cards stay listed when the terminal backend fails; only the session facts are lost.</summary>
    private AgentSessionDirectory CardsWithoutSessions()
    {
        try
        {
            return AgentSessionDirectoryBuilder.Build(
                [], _annotationDesktop(), LocateAgentSessionCard, ListAgentCards);
        }
        catch (Exception ex)
        {
            TrayApp.Log("Agent cards refresh failed: " + ex);
            return AgentSessionDirectory.Empty;
        }
    }

    /// <summary>Flies the camera to the card that owns the session. Only the current desktop can be visited.</summary>
    internal bool FlyToAgentSession(Guid cardId)
    {
        if (_disposed || _annotationDocument == null || CurrentMode != OverviewMode.Zooming) return false;
        var card = _annotationDocument.Items.FirstOrDefault(item =>
            item.Id == cardId && MissionAgentCard.IsCard(item));
        if (card == null || card.InInventory || card.DesktopId != _annotationDesktop()) return false;

        if (IsStartupIntroActive) FinishStartupIntro(refresh: false);
        PauseGuidedTutorial();
        CancelInertia();
        StopWindowNavigation();
        CancelSmoothZoom();
        CancelInteraction();
        CloseActiveMenus();
        _startupIntroLanded = false;
        _agentSessionsDrawer?.ClosePeek();

        Selection.Replace([new(CanvasItemKind.Annotation, cardId)]);
        _annotationTool?.Select(cardId);

        var area = _screens.PrimaryWorkingArea;
        var bounds = card.Bounds;
        double zoom = Math.Clamp(ZoneGeometry.Fit(
            new WorldRect { X = bounds.X, Y = bounds.Y, W = bounds.Width, H = bounds.Height }, area).Zoom, 0.75, 1.25);
        if (double.IsNaN(zoom) || double.IsInfinity(zoom)) zoom = 1;
        var target = new CanvasCamera(
            bounds.X + bounds.Width / 2 - (area.X + area.Width / 2.0) / zoom,
            bounds.Y + bounds.Height / 2 - (area.Y + area.Height / 2.0) / zoom,
            zoom);
        bool started = NavigateToCamera(target);
        if (!started) ReconcileVisuals();
        FocusOverview();
        return started;
    }

    private void DisposeAgentSessions()
    {
        _agentNameDialog?.Close();
        AfterModeChanged -= OnAgentSessionsModeChanged;
        _agentSessionsTimer?.Stop();
        _agentSessionsTimer?.Dispose();
        _agentSessionsTimer = null;
        try { _agentSessionsRequest?.Cancel(); }
        catch (ObjectDisposedException) { }
        _agentSessionsRequest = null;
        _agentSessionsDrawer?.Dispose();
        _agentSessionsDrawer = null;
    }
}
