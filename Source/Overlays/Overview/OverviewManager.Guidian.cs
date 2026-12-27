using System;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using CanvasDesktop.Agent;
using CanvasDesktop.Ai.Guidian;
using FormsTimer = System.Windows.Forms.Timer;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private static readonly TimeSpan FocusedTaskRefreshInterval = TimeSpan.FromMinutes(5);

    private FocusedTaskWindow? _focusedTaskWindow;
    private FormsTimer? _focusedTaskTimer;
    private CancellationTokenSource? _focusedTaskRequest;
    private GuidianSession? _focusedTaskSession;
    private GuidianSnapshot? _focusedTaskSnapshot;
    private DateTimeOffset _lastFocusedTaskAttempt;
    private bool _focusedTaskAttached;
    private readonly GuidianNavigation _guidianNavigation = new();

    internal FocusedTaskWindow? FocusedTaskWindow => _focusedTaskWindow;

    private GuidianSession Guidian => GuidianServices.Get(_appConfig);

    private void AttachGuidian()
    {
        if (_focusedTaskAttached) return;
        _focusedTaskAttached = true;
        AfterModeChanged += OnGuidianModeChanged;
        ViewCameraChanged += UpdateGuidianNavigation;
        ViewCameraChanged += InvalidatePendingGuidianNavigation;
        WindowNavigationStarted += InvalidatePendingGuidianNavigation;
        AttachGuidianBrowser();
        RefreshGuidianPlaces();
        // The widget is passive: it refreshes on demand and on a slow timer, never by polling while hidden.
        _focusedTaskTimer = new() { Interval = (int)FocusedTaskRefreshInterval.TotalMilliseconds };
        _focusedTaskTimer.Tick += (_, _) =>
        {
            if (_focusedTaskWindow is { IsVisible: true }) RefreshFocusedTask();
        };
    }

    private void OnGuidianModeChanged(OverviewMode from, OverviewMode to)
    {
        if (to == OverviewMode.Zooming)
        {
            _focusedTaskTimer?.Start();
            PostFocusedTask(_focusedTaskSnapshot ?? Guidian.Snapshot);
            RefreshFocusedTask();
        }
        else
        {
            _focusedTaskTimer?.Stop();
            _focusedTaskWindow?.Present(false, _screens.PrimaryWorkingArea);
            StopGuidianBrowserRefresh();
        }
    }

    /// <summary>Requests a refresh; overlapping requests are dropped instead of queued.</summary>
    private void RefreshFocusedTask()
    {
        try { _ = RefreshFocusedTaskAsync(); }
        catch (Exception ex) { TrayApp.Log("Guidian focus refresh failed: " + ex); }
    }

    internal async Task RefreshFocusedTaskAsync()
    {
        if (_disposed || _focusedTaskRequest != null) return;
        GuidianSession session = Guidian;
        if (!ReferenceEquals(_focusedTaskSession, session)) _lastFocusedTaskAttempt = default;
        var request = new CancellationTokenSource();
        _focusedTaskRequest = request;
        try
        {
            if (!ReferenceEquals(_focusedTaskSession, session))
            {
                if (_focusedTaskSession != null) _focusedTaskSession.StateChanged -= OnGuidianStateChanged;
                _focusedTaskSession = session;
                _focusedTaskSession.StateChanged += OnGuidianStateChanged;
            }
            PostFocusedTask(session.Snapshot);
            var now = DateTimeOffset.UtcNow;
            var lastSuccess = session.Snapshot.RefreshedAt ?? default;
            if (!ShouldRefreshFocusedTask(now, _lastFocusedTaskAttempt, lastSuccess)) return;
            _lastFocusedTaskAttempt = now;
            await session.RefreshAsync(request.Token);
            if (_disposed || request.IsCancellationRequested) return;
            PostFocusedTask(session.Snapshot);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            TrayApp.Log("Guidian focus refresh failed: " + ex);
        }
        finally
        {
            if (ReferenceEquals(_focusedTaskRequest, request)) _focusedTaskRequest = null;
            request.Dispose();
        }
    }

    internal static bool ShouldRefreshFocusedTask(DateTimeOffset now, DateTimeOffset lastAttempt, DateTimeOffset lastSuccess)
        => now - lastAttempt >= FocusedTaskRefreshInterval && now - lastSuccess >= FocusedTaskRefreshInterval;

    private void OnGuidianStateChanged(GuidianSnapshot snapshot) => PostFocusedTask(snapshot);

    /// <summary>Applies a snapshot on the dispatcher that owns the card.</summary>
    private void PostFocusedTask(GuidianSnapshot snapshot)
    {
        void Apply()
        {
            if (_disposed) return;
            _focusedTaskSnapshot = snapshot;
            // Nothing to report while disconnected: the card is optional, so it only appears once
            // Guidian has an account state to show, instead of greeting every canvas with it.
            if (!_appConfig.GuidianShowFocusedTask || snapshot.State == GuidianConnectionState.Disconnected)
            {
                _focusedTaskWindow?.Present(false, _screens.PrimaryWorkingArea);
                SyncGuidianBrowserRefresh();
                return;
            }
            FocusedTaskWindow window = EnsureFocusedTaskWindow();
            window.SetCanvasOwner(CanvasPanelOwner);
            window.Update(FocusedTaskState.From(snapshot));
            window.Panel.UpdateDetails(snapshot);
            UpdateGuidianNavigation();
            window.Present(CurrentMode == OverviewMode.Zooming, _screens.PrimaryWorkingArea);
            SyncGuidianBrowserRefresh();
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) Apply();
        else dispatcher.BeginInvoke((Action)Apply);
    }

    private FocusedTaskWindow EnsureFocusedTaskWindow()
    {
        if (_focusedTaskWindow == null)
        {
            _focusedTaskWindow = new FocusedTaskWindow(_screens.PrimaryWorkingArea)
            {
                ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar,
                AfterRaise = RaiseAgentSessionsDrawerAbovePanels
            };
            _focusedTaskWindow.Panel.OpenGuidian += NavigateGuidian;
        }
        return _focusedTaskWindow;
    }

    private void RefreshGuidianPlaces()
    {
        if (_disposed) return;
        _guidianNavigation.Refresh(_placeholderWorkspace?.Document.Items ?? Enumerable.Empty<WorkspaceItem>(),
            _annotationDesktop(), Guidian.Options.Issuer);
        UpdateGuidianNavigation();
    }

    /// <summary>Keeps an auto-browser origin aligned with the window's live world rect.</summary>
    private void RefreshGuidianWindowOrigin()
    {
        if (_disposed) return;
        IntPtr target = _guidianNavigation.WindowTarget;
        if (target == IntPtr.Zero) return;
        WorldRect? bounds = _mainCanvas.Windows.TryGetValue(target, out WorldRect world) ? world : null;
        _guidianNavigation.RefreshWindowBounds(target, bounds, _annotationDesktop());
    }

    private void UpdateGuidianNavigation()
    {
        RefreshGuidianWindowOrigin();
        SyncGuidianBrowserRefresh();
        if (_focusedTaskWindow == null) return;
        GuidianNavigationAction action = GuidianNavigation.Decide(
            _guidianNavigation.CanReturn(ViewCamera, _screens.PrimaryWorkingArea),
            HasTrackedGuidianBrowser,
            _guidianNavigation.HasPlaces);
        _focusedTaskWindow.Panel.SetNavigationLabel(action switch
        {
            GuidianNavigationAction.Return => "Return",
            GuidianNavigationAction.OpenBrowser => "Open in Guidian",
            _ => "Focus Guidian"
        });
    }

    private void NavigateGuidian()
    {
        // Repeated clicks during this exact flight do not restart it or replace its origin.
        if (_guidianNavigation.IsFlightActive(_windowFlight)) return;
        if (DesktopHandoffPending) return;
        var viewport = _screens.PrimaryWorkingArea;
        GuidianNavigationAction action = GuidianNavigation.Decide(
            _guidianNavigation.CanReturn(ViewCamera, viewport),
            HasTrackedGuidianBrowser,
            _guidianNavigation.HasPlaces);
        if (action == GuidianNavigationAction.Return && _guidianNavigation.StartingCamera is { } start)
        {
            if (NavigateToCamera(start)) _guidianNavigation.TrackFlight(_windowFlight, returning: true);
            UpdateGuidianNavigation();
            return;
        }
        if (action == GuidianNavigationAction.FocusBrowser && _guidianBrowserMatch is { } match)
        {
            // Revalidate the live address bar off-thread before moving the canvas.
            _ = ConfirmAndFocusGuidianBrowserAsync(match);
            return;
        }
        FocusGuidianPlaceOrOpenBrowser(viewport);
        UpdateGuidianNavigation();
    }

    private void FocusGuidianPlaceOrOpenBrowser(ScreenRect viewport)
    {
        if (_guidianNavigation.Nearest(ViewCamera, viewport) is { } place)
        {
            var target = _guidianNavigation.BeginFocus(place, _annotationDesktop(), ViewCamera, viewport);
            if (NavigateToCamera(target)) _guidianNavigation.TrackFlight(_windowFlight, returning: false);
            else _guidianNavigation.Clear();
        }
        else
        {
            try { AiServices.OpenBrowser(new Uri(Guidian.Options.Issuer + "/roadmap")); }
            catch (Exception ex) { TrayApp.Log("Could not open Guidian: " + ex.GetType().Name); }
        }
    }

    private void DisposeGuidian()
    {
        AfterModeChanged -= OnGuidianModeChanged;
        ViewCameraChanged -= UpdateGuidianNavigation;
        ViewCameraChanged -= InvalidatePendingGuidianNavigation;
        WindowNavigationStarted -= InvalidatePendingGuidianNavigation;
        DisposeGuidianBrowser();
        _guidianNavigation.Clear();
        _guidianNavigation.EndFlight(_windowFlight, completed: false);
        _focusedTaskTimer?.Stop();
        _focusedTaskTimer?.Dispose();
        _focusedTaskTimer = null;
        try { _focusedTaskRequest?.Cancel(); }
        catch (ObjectDisposedException) { }
        _focusedTaskRequest = null;
        if (_focusedTaskSession != null) _focusedTaskSession.StateChanged -= OnGuidianStateChanged;
        _focusedTaskSession = null;
        _focusedTaskWindow?.Dispose();
        _focusedTaskWindow = null;
    }
}
