using System;
using System.Collections.Generic;

namespace CanvasDesktop.Overlays;

/// <summary>
/// The slice of <see cref="OverviewManager"/> that the orchestrator drives.
/// Lets tests stand in a fake without spinning up D3D11 + per-monitor forms.
/// </summary>
internal interface IOverviewController
{
    event Action<OverviewMode, OverviewMode>? BeforeModeChanged;
    IReadOnlyList<IntPtr> MonitorHandles { get; }
    OverviewMode CurrentMode { get; }
    bool ShowTaskbarInCanvas => true;
    void TransitionTo(OverviewMode target, bool syncCameraOnClose = true, bool zoomOutOnOpen = false);
    bool NavigateToWindow(IntPtr window);
    void RememberViewForReturn() { }
    bool ReturnToPreviousView() => false;
    bool WindowNavigationActive => false;
    bool NavigateToCamera(CanvasCamera target, bool landInDesktopView = false, double? duration = null, bool fixedDuration = false) => false;
    bool ToggleOverviewShortcut() => false;
    bool RecallBookmark(int slot) => false;
    void HandleEscape();
    bool TryRecoverDesktopHandoff() => false;
    bool TryOpenDesktopHandoffRecovery() => TryRecoverDesktopHandoff();
    bool DesktopHandoffPending => false;
    bool CanvasInputSuspended => false;
    bool OverviewHotkeySuspended => CanvasInputSuspended;
    bool GuidedTutorialActive => false;
    void PanGuidedTutorial(int x,int y) { }
    bool CancelInteraction();
    bool StartupIntroInputSuppressed => false;
    bool TrySkipStartupIntro() => false;
    void CancelStartupIntro() { }
    void CancelInertia();
    void CancelSmoothZoom() { }
    void SyncCamera();
    void BeginPan(long? timestamp = null) => CancelInertia();
    void RecordPanDelta(int dx, int dy, long? timestamp = null);
    void ReleaseInertia(long? timestamp = null);
}
