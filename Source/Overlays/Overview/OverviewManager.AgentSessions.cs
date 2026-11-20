using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop;

internal sealed partial class OverviewManager
{
    private AgentSessionsDrawerWindow? _agentSessionsDrawer;
    private System.Windows.Forms.Timer? _agentSessionsTimer;
    private CancellationTokenSource? _agentSessionsRequest;
    private bool _agentSessionsAttached;

    internal AgentSessionsDrawerWindow? AgentSessionsDrawer => _agentSessionsDrawer;

    private bool ReduceAgentSessionsMotion
        => _appConfig.ReduceStartupMotion || !System.Windows.SystemParameters.ClientAreaAnimation;

    private void AttachAgentSessions()
    {
        if (_agentSessionsAttached) return;
        _agentSessionsAttached = true;
        AfterModeChanged += OnAgentSessionsModeChanged;
        _agentSessionsTimer = new() { Interval = 8000 };
        _agentSessionsTimer.Tick += (_, _) => RefreshAgentSessions();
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
            _agentSessionsDrawer.Panel.RefreshRequested += RefreshAgentSessions;
            _agentSessionsDrawer.RefreshRequested += RefreshAgentSessions;
        }
        _agentSessionsDrawer.SetCanvasOwner(CanvasPanelOwner);
        return _agentSessionsDrawer;
    }

    internal async void RefreshAgentSessions()
    {
        if (_disposed || _annotationDocument == null || _agentSessionsRequest != null) return;
        var drawer = _agentSessionsDrawer;
        if (drawer == null) return;

        using var request = new CancellationTokenSource();
        _agentSessionsRequest = request;
        drawer.Panel.SetStatus("Reading Herdr sessions\u2026");
        try
        {
            var sessions = await HerdrSessions.ListSessions(request.Token);
            if (_disposed || request.IsCancellationRequested) return;
            var directory = AgentSessionDirectoryBuilder.Build(sessions, _annotationDesktop(), LocateAgentSessionCard);
            string? status = directory.OrphanedCount == 0 ? null
                : directory.OrphanedCount == 1
                    ? "1 session lost its agent card and cannot fly there."
                    : $"{directory.OrphanedCount} sessions lost their agent cards and cannot fly there.";
            drawer.Panel.Update(directory, status, ReduceAgentSessionsMotion);
            drawer.Present(CurrentMode == OverviewMode.Zooming, _screens.PrimaryWorkingArea, ReduceAgentSessionsMotion);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is HerdrException or InvalidOperationException or System.Text.Json.JsonException
            or System.IO.IOException or System.ComponentModel.Win32Exception)
        {
            if (_disposed) return;
            drawer.Panel.Update(AgentSessionDirectory.Empty, "Herdr sessions are unavailable: " + ex.Message, true);
            drawer.Present(CurrentMode == OverviewMode.Zooming, _screens.PrimaryWorkingArea, true);
        }
        finally
        {
            if (ReferenceEquals(_agentSessionsRequest, request)) _agentSessionsRequest = null;
        }
    }

    private AgentSessionCardLocation? LocateAgentSessionCard(Guid cardId)
    {
        var item = _annotationDocument?.Items.FirstOrDefault(candidate =>
            candidate.Id == cardId && MissionAgentCard.IsCard(candidate));
        if (item == null) return null;
        var card = new MissionAgentCard(item);
        return new(cardId, card.Name, item.DesktopId, item.Bounds, item.InInventory, item.AgentWorkingFolder);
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
        AfterModeChanged -= OnAgentSessionsModeChanged;
        _agentSessionsTimer?.Stop();
        _agentSessionsTimer?.Dispose();
        _agentSessionsTimer = null;
        _agentSessionsRequest?.Cancel();
        _agentSessionsRequest = null;
        _agentSessionsDrawer?.Dispose();
        _agentSessionsDrawer = null;
    }
}