using System;
using System.Threading;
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

    internal FocusedTaskWindow? FocusedTaskWindow => _focusedTaskWindow;

    private GuidianSession Guidian => GuidianServices.Get(_appConfig);

    private void AttachGuidian()
    {
        if (_focusedTaskAttached) return;
        _focusedTaskAttached = true;
        AfterModeChanged += OnGuidianModeChanged;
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
                return;
            }
            FocusedTaskWindow window = EnsureFocusedTaskWindow();
            window.SetCanvasOwner(CanvasPanelOwner);
            window.Update(FocusedTaskState.From(snapshot));
            window.Panel.UpdateDetails(snapshot);
            window.Present(CurrentMode == OverviewMode.Zooming, _screens.PrimaryWorkingArea);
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
                ClampBelowTaskbar = () => ShouldClampCanvasPanelsBelowTaskbar
            };
            _focusedTaskWindow.Panel.OpenGuidian += () =>
            {
                try { AiServices.OpenBrowser(new Uri(Guidian.Options.Issuer + "/roadmap")); }
                catch (Exception ex) { TrayApp.Log("Could not open Guidian: " + ex.GetType().Name); }
            };
        }
        return _focusedTaskWindow;
    }

    private void DisposeGuidian()
    {
        AfterModeChanged -= OnGuidianModeChanged;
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
