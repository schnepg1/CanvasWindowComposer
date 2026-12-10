using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.Ai.Guidian;
using FormsTimer = System.Windows.Forms.Timer;

namespace CanvasDesktop.Overlays;

// Bounded, coalesced recognition of an open browser window that already shows the
// configured Guidian origin. Only windows the canvas already tracks are inspected,
// only the active address bar is read, and nothing is written to the workspace.
internal sealed partial class OverviewManager
{
    private static readonly TimeSpan GuidianBrowserRefreshInterval = TimeSpan.FromSeconds(3);

    private GuidianBrowserDiscovery? _guidianBrowserDiscovery;
    private GuidianBrowserMatch? _guidianBrowserMatch;
    private FormsTimer? _guidianBrowserTimer;
    private CancellationTokenSource? _guidianBrowserCancel;
    private CancellationToken _guidianBrowserToken;
    private int _guidianBrowserScanRunning;
    private int _guidianBrowserConfirmRunning;
    private long _guidianNavigationGeneration;
    private bool _guidianBrowserRefreshActive;
    // Bumped on start/stop/dispose so results from an outdated issuer/desktop/mode
    // context are discarded instead of being applied to the current one.
    private int _guidianBrowserGeneration;

    /// <summary>
    /// Address bars are only read while the Guidian card is enabled, connected and
    /// actually on screen. Scanning another app's address bar is a privacy and CPU
    /// cost that must be paid only when the user can act on the result.
    /// </summary>
    internal static bool ShouldScanGuidianBrowser(bool cardEnabled, GuidianConnectionState connection,
        OverviewMode mode, bool cardVisible)
        // Error/stale/rate-limited states still show a useful card and must still
        // focus an already-open Guidian browser, so only Disconnected is gated out.
        => cardEnabled && connection != GuidianConnectionState.Disconnected
            && mode == OverviewMode.Zooming && cardVisible;

    private bool GuidianCardActive
        => !_disposed && _focusedTaskSnapshot is { } snapshot
            && ShouldScanGuidianBrowser(_appConfig.GuidianShowFocusedTask, snapshot.State, CurrentMode,
                _focusedTaskWindow is { IsVisible: true });

    private void AttachGuidianBrowser()
    {
        if (_guidianBrowserDiscovery != null) return;
        _guidianBrowserDiscovery = new GuidianBrowserDiscovery(
            new ChromiumAddressBarReader(),
            pid => _win32.GetProcessInfo(pid).exe,
            handle => _win32.GetWindowProcessId(handle));
        _guidianBrowserTimer = new FormsTimer { Interval = (int)GuidianBrowserRefreshInterval.TotalMilliseconds };
        _guidianBrowserTimer.Tick += (_, _) => RefreshGuidianBrowser();
    }

    private void StartGuidianBrowserRefresh()
    {
        if (_guidianBrowserRefreshActive) return;
        _guidianBrowserCancel = new CancellationTokenSource();
        _guidianBrowserToken = _guidianBrowserCancel.Token;
        _guidianBrowserRefreshActive = true;
        Interlocked.Increment(ref _guidianBrowserGeneration);
        _guidianBrowserTimer?.Start();
        RefreshGuidianBrowser();
    }

    private void StopGuidianBrowserRefresh()
    {
        if (!_guidianBrowserRefreshActive) return;
        _guidianBrowserRefreshActive = false;
        Interlocked.Increment(ref _guidianBrowserGeneration);
        _guidianBrowserTimer?.Stop();
        _guidianBrowserCancel?.Cancel();
        _guidianBrowserCancel?.Dispose();
        _guidianBrowserCancel = null;
        // Drop the recognition cache; the Return origin in GuidianNavigation is
        // independent and must survive leaving the overview.
        _guidianBrowserMatch = null;
    }

    /// <summary>Starts or stops scanning as the Guidian card's eligibility changes.</summary>
    private void SyncGuidianBrowserRefresh()
    {
        if (GuidianCardActive) StartGuidianBrowserRefresh();
        else StopGuidianBrowserRefresh();
    }

    private bool HasTrackedGuidianBrowser
        => _guidianBrowserMatch is { } match && BrowserMatchStillTracked(match);

    /// <summary>Requests a coalesced scan; overlapping requests are dropped instead of queued.</summary>
    private void RefreshGuidianBrowser()
    {
        if (_disposed || _guidianBrowserDiscovery == null) return;
        if (!GuidianCardActive) { StopGuidianBrowserRefresh(); return; }
        if (Interlocked.CompareExchange(ref _guidianBrowserScanRunning, 1, 0) != 0) return;
        _ = ScanGuidianBrowserAsync();
    }

    private async Task ScanGuidianBrowserAsync()
    {
        try
        {
            GuidianBrowserDiscovery? discovery = _guidianBrowserDiscovery;
            int generation = Volatile.Read(ref _guidianBrowserGeneration);
            List<GuidianBrowserCandidate> candidates = TrackedBrowserCandidates();
            // Read UI-thread-owned values before leaving the dispatcher.
            Guid desktop = _annotationDesktop();
            string issuer = Guidian.Options.Issuer;
            GuidianBrowserScanResult result = default;
            if (discovery != null && candidates.Count > 0 && !_guidianBrowserToken.IsCancellationRequested)
                result = await discovery
                    .ScanAsync(candidates, desktop, issuer, _guidianBrowserToken)
                    .ConfigureAwait(false);
            PostGuidianBrowserScan(result, generation, desktop, issuer);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { TrayApp.Log("Guidian browser scan failed: " + ex.GetType().Name); }
        finally { Interlocked.Exchange(ref _guidianBrowserScanRunning, 0); }
    }

    /// <summary>Only windows the canvas already tracks are inspected; the desktop is not enumerated.</summary>
    private List<GuidianBrowserCandidate> TrackedBrowserCandidates()
    {
        var list = new List<GuidianBrowserCandidate>();
        uint ownPid = (uint)Environment.ProcessId;
        foreach (IntPtr handle in _mainCanvas.Windows.Keys)
        {
            if (list.Count >= GuidianBrowserDiscovery.MaxTrackedCandidates) break;
            uint pid = _win32.GetWindowProcessId(handle);
            if (pid == 0 || pid == ownPid || !_win32.IsWindowVisible(handle)) continue;
            list.Add(new GuidianBrowserCandidate(handle, pid));
        }
        return list;
    }

    private void PostGuidianBrowserScan(GuidianBrowserScanResult result, int generation, Guid desktop, string issuer)
    {
        void Apply()
        {
            if (_disposed) return;
            if (generation != Volatile.Read(ref _guidianBrowserGeneration)
                || _annotationDesktop() != desktop
                || !string.Equals(Guidian.Options.Issuer, issuer, StringComparison.Ordinal)) return;
            if (result.Match != null) _guidianBrowserMatch = result.Match;
            // A busy/incomplete scan cannot prove the previous match moved away.
            else if (!result.Retryable) _guidianBrowserMatch = null;
            UpdateGuidianNavigation();
        }
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) Apply();
        else _ = dispatcher.BeginInvoke((Action)Apply);
    }

    private bool BrowserMatchStillTracked(GuidianBrowserMatch match)
        => !_disposed && _mainCanvas.Windows.ContainsKey(match.Handle)
            && _win32.IsWindowVisible(match.Handle)
            && _win32.GetWindowProcessId(match.Handle) == match.ProcessId
            && _annotationDesktop() == match.DesktopId;

    private void InvalidatePendingGuidianNavigation() => _guidianNavigationGeneration++;

    internal static bool IsGuidianConfirmationCurrent(long requestedGeneration, long currentGeneration,
        CanvasCamera requestedCamera, CanvasCamera currentCamera, bool navigationActive, bool handoffPending)
        => requestedGeneration == currentGeneration && requestedCamera == currentCamera
            && !navigationActive && !handoffPending;

    /// <summary>Re-reads the navigation target before acting, then falls back to saved places.</summary>
    private async Task ConfirmAndFocusGuidianBrowserAsync(GuidianBrowserMatch match)
    {
        if (Interlocked.CompareExchange(ref _guidianBrowserConfirmRunning, 1, 0) != 0) return;
        int generation = Volatile.Read(ref _guidianBrowserGeneration);
        long navigationGeneration = _guidianNavigationGeneration;
        CanvasCamera startingCamera = ViewCamera;
        Guid desktop = _annotationDesktop();
        string issuer = Guidian.Options.Issuer;
        GuidianBrowserConfirmResult confirm = GuidianBrowserConfirmResult.Retryable;
        try
        {
            GuidianBrowserDiscovery? discovery = _guidianBrowserDiscovery;
            if (discovery != null && !_guidianBrowserToken.IsCancellationRequested)
                confirm = await discovery.ConfirmAsync(match, issuer, _guidianBrowserToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { TrayApp.Log("Guidian browser confirm failed: " + ex.GetType().Name); }
        finally { Interlocked.Exchange(ref _guidianBrowserConfirmRunning, 0); }

        void Apply()
        {
            if (_disposed) return;
            // Issuer, desktop, or mode changed while the re-read was in flight:
            // drop the result instead of acting on an outdated target.
            if (generation != Volatile.Read(ref _guidianBrowserGeneration)
                || _annotationDesktop() != desktop
                || !string.Equals(Guidian.Options.Issuer, issuer, StringComparison.Ordinal)) return;
            // A later pan, zoom, flight or desktop handoff supersedes the click.
            // Never replace that action or open a browser as its fallback.
            if (!IsGuidianConfirmationCurrent(navigationGeneration, _guidianNavigationGeneration,
                startingCamera, ViewCamera, WindowNavigationActive, DesktopHandoffPending)) return;
            if (confirm == GuidianBrowserConfirmResult.Confirmed && BrowserMatchStillTracked(match)
                && !_guidianNavigation.IsFlightActive(_windowFlight) && !DesktopHandoffPending
                && _mainCanvas.Windows.TryGetValue(match.Handle, out WorldRect world)
                && !world.PinnedToScreen && !world.InInventory)
            {
                // Record the origin before the flight so the same Return control
                // works for an automatically found browser, not only saved places.
                _guidianNavigation.BeginWindowFocus(match.Handle, world, desktop, startingCamera);
                if (NavigateToWindow(match.Handle))
                {
                    _guidianNavigation.TrackFlight(_windowFlight, returning: false);
                    UpdateGuidianNavigation();
                    return;
                }
                _guidianNavigation.Clear();
            }
            // A transient busy/timeout read is not proof the page moved: keep the
            // cached match and never open a duplicate browser for a stuck reader.
            if (confirm == GuidianBrowserConfirmResult.Retryable && BrowserMatchStillTracked(match))
            {
                UpdateGuidianNavigation();
                return;
            }
            if (ReferenceEquals(_guidianBrowserMatch, match)) _guidianBrowserMatch = null;
            FocusGuidianPlaceOrOpenBrowser(_screens.PrimaryWorkingArea);
            UpdateGuidianNavigation();
        }
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) Apply();
        else _ = dispatcher.BeginInvoke((Action)Apply);
    }

    private void DisposeGuidianBrowser()
    {
        _guidianBrowserRefreshActive = false;
        Interlocked.Increment(ref _guidianBrowserGeneration);
        _guidianBrowserTimer?.Stop();
        _guidianBrowserTimer?.Dispose();
        _guidianBrowserTimer = null;
        try { _guidianBrowserCancel?.Cancel(); }
        catch (ObjectDisposedException) { }
        _guidianBrowserCancel?.Dispose();
        _guidianBrowserCancel = null;
        _guidianBrowserDiscovery = null;
        _guidianBrowserMatch = null;
    }
}
