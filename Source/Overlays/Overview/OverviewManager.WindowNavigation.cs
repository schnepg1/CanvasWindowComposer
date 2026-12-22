using System;
using System.Diagnostics;
using System.Windows.Forms;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private WindowNavigationFlight? _windowFlight;
    private Timer? _windowFlightTimer;
    private readonly Stopwatch _windowFlightClock = new();
    private IntPtr _windowFlightTarget;
    private IntPtr _navigationDisplayTarget;
    private uint _windowFlightPid;
    private bool _cameraFlightLandsInDesktop;
    private CanvasCamera? _returnViewCamera;
    private OverviewMode _returnViewMode;

    public bool WindowNavigationActive => _windowFlight != null;

    public void RememberViewForReturn()
    {
        // Keep the first view while a window flight is still running so a fast
        // second Alt+Tab does not replace it with a mid-flight camera.
        if (_disposed || DesktopHandoffPending || WindowNavigationActive) return;
        _returnViewCamera = CurrentMode == OverviewMode.Hidden ? _mainCanvas.Camera : ViewCamera;
        _returnViewMode = CurrentMode == OverviewMode.Hidden ? OverviewMode.Hidden : OverviewMode.Zooming;
    }

    public bool ReturnToPreviousView()
    {
        if (_disposed || _returnViewCamera is not { } camera) return false;
        var mode = _returnViewMode;
        _returnViewCamera = null;
        return NavigateToCamera(camera, landInDesktopView: mode == OverviewMode.Hidden);
    }
    internal event Action? WindowNavigationStarted;
    internal event Action? WindowNavigationEnded;

    public bool NavigateToWindow(IntPtr window)
    {
        window = _placeholderWorkspace?.ResolveMainNavigationWindow(window) ?? window;
        if (!_disposed && DesktopHandoffPending)
        {
            // Claim the selection so the shell coordinator cannot commit its
            // synchronous fallback during the pending native placement.
            var identity = _wm.GetDesktopHandoffNavigationIdentity(window);
            var desktop = _wm.DesktopHandoffNavigationDesktop;
            _navigationAfterDesktopHandoff = () =>
            {
                if (identity is { } token && _wm.DesktopHandoffNavigationDesktop == desktop
                    && _wm.IsDesktopHandoffNavigationIdentityCurrent(token))
                    NavigateToWindow(window);
            };
            return TryRecoverDesktopHandoff();
        }
        if (!_disposed && _wm.NavigateInventoryWindow(window)) return true;
        if (_disposed
            || !_mainCanvas.Windows.TryGetValue(window, out var world) || world.PinnedToScreen
            || !_win32.IsWindowVisible(window) || _win32.GetWindowProcessId(window) == 0) return false;
        if (_windowFlightTarget == window && WindowNavigationActive) return true;
        if (IsStartupIntroActive) FinishStartupIntro(refresh: false);
        PauseGuidedTutorial();
        CancelInertia();
        CancelSmoothZoom();
        CancelInteraction();
        CloseActiveMenus();
        _tutorialReading = false;
        _startupIntroLanded = false;
        if ((_win32.GetWindowStyle(window) & (int)WINDOW_STYLE.WS_MINIMIZE) != 0)
        {
            // A taskbar click on the current app normally minimizes it. Treat
            // this explicit choice as navigation and retain the app's open state.
            if (!_win32.RestoreForNavigation(window).Accepted) return false;
            _mainCanvas.ExpandWindow(window);
            if ((_win32.GetWindowStyle(window) & (int)WINDOW_STYLE.WS_MAXIMIZE) != 0)
                _mainCanvas.MaximizeWindow(window);
        }
        if (CurrentMode != OverviewMode.Zooming) TransitionTo(OverviewMode.Zooming);
        _windowFlightTarget = window;
        _navigationDisplayTarget = window;
        _cameraFlightLandsInDesktop = false;
        RefreshOverviewWindows();
        _windowFlightPid = _win32.GetWindowProcessId(window);
        var target = WindowNavigationFlight.Target(world, 1, _screens.PrimaryWorkingArea);
        _guidianNavigation.EndFlight(_windowFlight, completed: false);
        _windowFlight = new(ViewCamera, target, _screens.PrimaryWorkingArea,
            _appConfig.FlightDurationSeconds, _appConfig.FlightCruisingScale, _appConfig.FlightProfile,
            _appConfig.FlightFullDurationDistance, _appConfig.FlightFullClimbDistance);
        WindowNavigationStarted?.Invoke();
        if (!_appConfig.AnimateWindowNavigation || _prefersReducedStartupMotion())
        {
            AdvanceWindowNavigation(_windowFlight.FlightDuration);
            return true;
        }
        _windowFlightTimer ??= new Timer { Interval = 16 };
        _windowFlightTimer.Tick -= OnWindowFlightTick;
        _windowFlightTimer.Tick += OnWindowFlightTick;
        _windowFlightClock.Restart();
        _windowFlightTimer.Start();
        FocusOverview();
        return true;
    }

    public bool NavigateToCamera(CanvasCamera target, bool landInDesktopView = false, double? duration = null, bool fixedDuration = false)
    {
        if (_disposed) return false;
        if (DesktopHandoffPending)
        {
            var desktop = _wm.DesktopHandoffNavigationDesktop;
            _navigationAfterDesktopHandoff = () =>
            {
                if (_wm.DesktopHandoffNavigationDesktop == desktop)
                    NavigateToCamera(target, landInDesktopView, duration, fixedDuration);
            };
            return TryRecoverDesktopHandoff();
        }
        if (IsStartupIntroActive) FinishStartupIntro(refresh: false);
        PauseGuidedTutorial();
        CancelInertia();
        CancelSmoothZoom();
        CancelInteraction();
        CloseActiveMenus();
        _tutorialReading = false;
        _startupIntroLanded = false;

        _windowFlightTarget = IntPtr.Zero;
        _navigationDisplayTarget = IntPtr.Zero;
        _cameraFlightLandsInDesktop = landInDesktopView;

        if (CurrentMode != OverviewMode.Zooming) TransitionTo(OverviewMode.Zooming, zoomOutOnOpen: false);
        RefreshOverviewWindows();

        _guidianNavigation.EndFlight(_windowFlight, completed: false);
        _windowFlight = new(ViewCamera, target, _screens.PrimaryBounds,
            duration ?? _appConfig.FlightDurationSeconds, _appConfig.FlightCruisingScale, _appConfig.FlightProfile,
            _appConfig.FlightFullDurationDistance, _appConfig.FlightFullClimbDistance,
            fixedDuration: fixedDuration);
        WindowNavigationStarted?.Invoke();
        if (!_appConfig.AnimateWindowNavigation || _prefersReducedStartupMotion())
        {
            AdvanceWindowNavigation(_windowFlight.FlightDuration);
            return true;
        }

        _windowFlightTimer ??= new Timer { Interval = 16 };
        _windowFlightTimer.Tick -= OnWindowFlightTick;
        _windowFlightTimer.Tick += OnWindowFlightTick;
        _windowFlightClock.Restart();
        _windowFlightTimer.Start();
        FocusOverview();
        return true;
    }

    public bool ToggleOverviewShortcut()
    {
        if (_disposed || !_appConfig.EnableShortcutFlight) return false;

        if (CurrentMode == OverviewMode.Zooming)
        {
            if (_cameraFlightLandsInDesktop)
            {
                // Reversing landing: lift off back to configured zoom out
                var target = _camera.GetShortcutZoomOutCamera(_appConfig.EnableShortcutZoomOut ? _appConfig.ShortcutZoomOutAmount : 0, baseZoom: 1.0);
                return NavigateToCamera(target, landInDesktopView: false, duration: _appConfig.ShortcutFlightDuration, fixedDuration: true);
            }
            else
            {
                // Landing flight from current position back to desktop
                var (vx, vy) = _camera.ViewportCamera;
                var target = new CanvasCamera(vx, vy, 1.0);
                if (Math.Abs(_camera.Zoom - 1.0) < 0.001)
                {
                    TransitionTo(OverviewMode.Hidden, syncCameraOnClose: true);
                    return true;
                }
                return NavigateToCamera(target, landInDesktopView: true, duration: _appConfig.ShortcutFlightDuration, fixedDuration: true);
            }
        }
        else if (CurrentMode == OverviewMode.Hidden)
        {
            if (!_appConfig.EnableShortcutZoomOut || _appConfig.ShortcutZoomOutAmount <= 0)
            {
                TransitionTo(OverviewMode.Zooming, zoomOutOnOpen: false);
                return true;
            }

            TransitionTo(OverviewMode.Zooming, zoomOutOnOpen: false);
            var target = _camera.GetShortcutZoomOutCamera(_appConfig.ShortcutZoomOutAmount, baseZoom: 1.0);
            return NavigateToCamera(target, landInDesktopView: false, duration: _appConfig.ShortcutFlightDuration, fixedDuration: true);
        }

        return false;
    }

    private void OnWindowFlightTick(object? sender, EventArgs args)
        => AdvanceWindowNavigation(_windowFlightClock.Elapsed.TotalSeconds);

    internal void AdvanceWindowNavigation(double seconds)
    {
        if (_disposed || _windowFlight == null) return;
        if (CurrentMode != OverviewMode.Zooming)
        { StopWindowNavigation(); return; }

        if (_windowFlightTarget != IntPtr.Zero)
        {
            if (!_mainCanvas.HasWindow(_windowFlightTarget)
                || !_win32.IsWindowVisible(_windowFlightTarget)
                || _win32.GetWindowProcessId(_windowFlightTarget) != _windowFlightPid)
            { StopWindowNavigation(); return; }
        }

        double flightDuration = _windowFlight.FlightDuration;
        if (!_appConfig.AnimateWindowNavigation) seconds = flightDuration;
        var frame = _windowFlight.Sample(seconds);
        bool complete = seconds >= flightDuration;
        if (!complete) ObserveGestureMotion();
        _camera.SetTo(frame.X, frame.Y, frame.Zoom);
        if (complete) StopWindowNavigation(requestSettledFrame: false, completed: true);
        ReconcileVisuals();

        if (complete)
        {
            if (_windowFlightTarget != IntPtr.Zero && _mainCanvas.Windows.TryGetValue(_windowFlightTarget, out var world))
            {
                GoToWindow(_windowFlightTarget, world);
            }
            else if (_cameraFlightLandsInDesktop)
            {
                _cameraFlightLandsInDesktop = false;
                TransitionTo(OverviewMode.Hidden, syncCameraOnClose: true);
            }
        }
    }

    private void StopWindowNavigation(bool requestSettledFrame = true, bool completed = false)
    {
        bool wasActive = _windowFlight != null;
        _guidianNavigation.EndFlight(_windowFlight, completed);
        _windowFlight = null;
        _windowFlightClock.Stop();
        _windowFlightTimer?.Stop();
        if (CurrentMode == OverviewMode.Hidden) _navigationDisplayTarget = IntPtr.Zero;
        if (!wasActive) return;
        WindowNavigationEnded?.Invoke();
        if (CurrentMode != OverviewMode.Hidden && requestSettledFrame && !_disposed) _visualFrames.Request();
    }
}
