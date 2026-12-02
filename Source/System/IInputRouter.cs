using System;
using System.Collections.Generic;

namespace CanvasDesktop.Platform;

/// <summary>
/// Unified injectable source for everything the orchestrator listens to:
/// low-level mouse hook signals, system hotkeys, and Win32 window-lifecycle
/// events. Production wraps RawMouseInput + MessageWindow + Win32EventRouter
/// trio; tests use <c>FakeInputRouter</c> to drive synthetic input.
/// </summary>
internal readonly record struct PanSample(int Dx, int Dy, long Timestamp);

internal interface IInputRouter
{
    /// <summary>
    /// Raised on the UI thread when the hook has accumulated mouse input
    /// that needs draining (pan delta, drag end, or zoom notch).
    /// </summary>
    event Action? InputAvailable;

    IReadOnlyList<PanSample> DrainPanSamples() => Array.Empty<PanSample>();
    long? PanReleaseTimestamp => null;
    long? PanStartTimestamp => null;
    bool TryDrainPanDelta(out int dx, out int dy);
    bool TryDrainDragEnded();
    bool TryDrainZoom();

    event Action? DragStarted;
    event Action? ButtonDown;

    event Action? SearchHotkey;
    event Action? OverviewHotkey;
    event Action<int>? CameraBookmarkHotkey;

    /// <summary>
    /// Raised when the user presses Esc while the Esc hotkey is enabled.
    /// Esc is registered/unregistered on demand (via <see cref="EnableEscHotkey"/>
    /// / <see cref="DisableEscHotkey"/>) so we don't steal it globally.
    /// </summary>
    event Action? EscPressed;
    void EnableEscHotkey();
    void DisableEscHotkey();

    event Action<IntPtr>? WindowMinimized;
    event Action<IntPtr>? WindowDestroyed;
    event Action<IntPtr>? WindowShown;
    event Action<IntPtr>? WindowRestored;
    event Action<IntPtr>? WindowFocused;
    event Action<IntPtr>? WindowMoved;
    event Action<IntPtr>? WindowMoveEnded;
    event Action? AltTabStarted;
    event Action? AltTabEnded;
    // Intentional shell selection, distinct from focus/minimize/restore side effects.
    event Action<IntPtr>? WindowSelected;
    void SetTaskbarNavigationEnabled(bool enabled);
    void SetWindowSelectionTarget(Func<IntPtr, bool>? canSelect);

    bool Enabled { get; set; }
    void SetExtraPanSurfaces(IEnumerable<IntPtr> handles);
    void ClearExtraPanSurfaces();

    /// <summary>
    /// Install a system-wide block of middle-mouse-button clicks. Used while
    /// the overview is panning: the overlay is WS_EX_TRANSPARENT, so without
    /// this the MMB click would reach whatever app is under the cursor.
    /// </summary>
    void EnableMiddleButtonBlock();
    void DisableMiddleButtonBlock();
}
