using System;

namespace CanvasDesktop.Platform;

/// <summary>
/// Owns Win32 event hooks and exposes typed events.
/// Decouples TrayApp from raw WinEvent dispatching.
/// </summary>
internal sealed class Win32EventRouter : IDisposable
{
    public event Action<IntPtr>? WindowMinimized;   // minimize start
    public event Action<IntPtr>? WindowDestroyed;  // object destroy
    public event Action<IntPtr>? WindowShown;      // object show (top-level only)
    public event Action<IntPtr>? WindowRestored;   // minimize end
    public event Action<IntPtr>? WindowFocused;    // foreground
    public event Action<IntPtr>? WindowMoved;      // location change (top-level only)
    public event Action<IntPtr>? WindowMoveEnded;  // explicit native move/resize completed
    public event Action? AltTabStarted;
    public event Action? AltTabEnded;
    public event Action<IntPtr>? WindowSelected;
    private readonly TaskbarSelectionIntent? _taskbar;
    private readonly AltTabSelectionIntent? _altTab;
    private readonly Func<IntPtr, bool>? _canSelectWindow;

    private readonly UnhookWinEventSafeHandle _hookMinimize;
    private readonly UnhookWinEventSafeHandle _hookForeground;
    private readonly UnhookWinEventSafeHandle _hookSwitch;
    private readonly UnhookWinEventSafeHandle _hookObjectLifetime; // DESTROY + SHOW + HIDE
    private readonly UnhookWinEventSafeHandle _hookLocationChange;
    private readonly UnhookWinEventSafeHandle _hookMoveEnd;
    private readonly WINEVENTPROC _winEventProc;
    private long _lastEventTick, _eventCount;
    private readonly WindowEventHistory _history = new();

    internal object Diagnostics => new
    {
        EventCount = _eventCount,
        History = _history.Snapshot(),
        LastEventAgeMilliseconds = _eventCount == 0 ? (long?)null : Environment.TickCount64 - _lastEventTick,
        LifetimeHookAvailable = !_hookObjectLifetime.IsInvalid && !_hookObjectLifetime.IsClosed,
        ForegroundHookAvailable = !_hookForeground.IsInvalid && !_hookForeground.IsClosed,
        LocationHookAvailable = !_hookLocationChange.IsInvalid && !_hookLocationChange.IsClosed
    };

    public Win32EventRouter(TaskbarSelectionIntent? taskbar = null, AltTabSelectionIntent? altTab = null,
        Func<IntPtr, bool>? canSelectWindow = null)
    {
        _taskbar = taskbar;
        _altTab = altTab;
        _canSelectWindow = canSelectWindow;
        _winEventProc = OnWinEvent;

        uint flags = PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS;

        _hookMinimize = PInvoke.SetWinEventHook(
            PInvoke.EVENT_SYSTEM_MINIMIZESTART,
            PInvoke.EVENT_SYSTEM_MINIMIZEEND,
            null, _winEventProc, 0, 0, flags);

        _hookForeground = PInvoke.SetWinEventHook(
            PInvoke.EVENT_SYSTEM_FOREGROUND,
            PInvoke.EVENT_SYSTEM_FOREGROUND,
            null, _winEventProc, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT);

        _hookSwitch = PInvoke.SetWinEventHook(
            PInvoke.EVENT_SYSTEM_SWITCHSTART,
            PInvoke.EVENT_SYSTEM_SWITCHEND,
            null, _winEventProc, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT);

        _hookObjectLifetime = PInvoke.SetWinEventHook(
            PInvoke.EVENT_OBJECT_DESTROY, // 0x8001
            PInvoke.EVENT_OBJECT_HIDE,    // Include hide events in diagnostics outside Canvas view.
            null, _winEventProc, 0, 0, flags);

        _hookLocationChange = PInvoke.SetWinEventHook(
            PInvoke.EVENT_OBJECT_LOCATIONCHANGE,
            PInvoke.EVENT_OBJECT_LOCATIONCHANGE,
            null, _winEventProc, 0, 0, flags);
        _hookMoveEnd = PInvoke.SetWinEventHook(PInvoke.EVENT_SYSTEM_MOVESIZEEND,
            PInvoke.EVENT_SYSTEM_MOVESIZEEND, null, _winEventProc, 0, 0, flags);
    }

    private void OnWinEvent(HWINEVENTHOOK hWinEventHook, uint eventType, HWND hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        _lastEventTick = Environment.TickCount64; _eventCount++;
        if (eventType != PInvoke.EVENT_OBJECT_LOCATIONCHANGE
            && (eventType < PInvoke.EVENT_OBJECT_DESTROY
                || idObject == (int)OBJECT_IDENTIFIER.OBJID_WINDOW && idChild == 0
                    && (eventType == PInvoke.EVENT_OBJECT_DESTROY
                        || PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT) == hwnd)))
        {
            Span<char> name = stackalloc char[128];
            int length = PInvoke.GetClassName(hwnd, name);
            _history.Record(eventType, ((IntPtr)hwnd).ToInt64(), new string(name[..Math.Max(0, length)]), dwmsEventTime);
        }
        switch (eventType)
        {
            case PInvoke.EVENT_SYSTEM_MOVESIZEEND:
                WindowMoveEnded?.Invoke(hwnd);
                break;
            case PInvoke.EVENT_SYSTEM_MINIMIZESTART:
                // Match before minimization changes enrollment. Even an untracked
                // foreground's minimize must consume the click before focus falls back.
                bool selectedByMinimize = _taskbar?.TrySelect(hwnd, dwmsEventTime, minimizing: true) == true
                    && _canSelectWindow?.Invoke(hwnd) != false;
                WindowMinimized?.Invoke(hwnd);
                if (selectedByMinimize) WindowSelected?.Invoke(hwnd);
                break;

            case PInvoke.EVENT_OBJECT_DESTROY:
                // Fires for any child object; only forward top-level window destruction.
                if (idObject == (int)OBJECT_IDENTIFIER.OBJID_WINDOW)
                    WindowDestroyed?.Invoke(hwnd);
                break;

            case PInvoke.EVENT_OBJECT_SHOW:
                // Same — filter out tooltips, menus, child controls becoming visible.
                if (idObject == (int)OBJECT_IDENTIFIER.OBJID_WINDOW)
                    WindowShown?.Invoke(hwnd);
                break;

            case PInvoke.EVENT_SYSTEM_SWITCHSTART:
                _taskbar?.Cancel();
                AltTabStarted?.Invoke();
                break;

            case PInvoke.EVENT_SYSTEM_SWITCHEND:
                AltTabEnded?.Invoke();
                // SWITCHEND carries the chosen HWND, even for a quick switch
                // or an unmatched SWITCHSTART. Do not guess from transient focus.
                if (_canSelectWindow?.Invoke(hwnd) != false)
                {
                    _altTab?.CompleteNative();
                    WindowSelected?.Invoke(hwnd);
                }
                break;

            case PInvoke.EVENT_SYSTEM_MINIMIZEEND:
                WindowRestored?.Invoke(hwnd);
                break;

            case PInvoke.EVENT_SYSTEM_FOREGROUND:
                if (_canSelectWindow?.Invoke(hwnd) == true
                    && _altTab?.TryCompleteReleased(out bool selected) == true)
                {
                    AltTabEnded?.Invoke();
                    if (selected) WindowSelected?.Invoke(hwnd);
                    break;
                }
                if (_taskbar?.Enabled == true && _canSelectWindow?.Invoke(hwnd) != false
                    && !ShellSelectionInputHook.IsTaskbarWindow(hwnd)
                    && _taskbar?.TrySelect(hwnd, dwmsEventTime) == true)
                {
                    WindowSelected?.Invoke(hwnd);
                    break;
                }
                WindowFocused?.Invoke(hwnd);
                break;

            case PInvoke.EVENT_OBJECT_LOCATIONCHANGE:
                if (idObject == (int)OBJECT_IDENTIFIER.OBJID_WINDOW)
                    WindowMoved?.Invoke(hwnd);
                break;
        }
    }

    // The foreground event can precede enrollment. Retry only while the same click is pending.
    internal bool TryCompleteTaskbarSelection(long generation, HWND window, uint timestamp)
    {
        if (_canSelectWindow?.Invoke(window) != true || !PInvoke.IsWindow(window)
            || (PInvoke.GetWindowLong(window, WINDOW_LONG_PTR_INDEX.GWL_STYLE) & (int)WINDOW_STYLE.WS_MINIMIZE) != 0
            || ShellSelectionInputHook.IsTaskbarWindow(window)
            || _taskbar?.TrySelect(window, timestamp, settledGeneration: generation) != true) return false;
        WindowSelected?.Invoke(window);
        return true;
    }

    public void BeginKeyboardSwitch() => AltTabStarted?.Invoke();
    public void CompleteKeyboardSwitch(IntPtr window, bool selected)
    {
        AltTabEnded?.Invoke();
        if (selected) WindowSelected?.Invoke(window);
    }

    public void Dispose()
    {
        _hookMinimize.Dispose();
        _hookForeground.Dispose();
        _hookSwitch.Dispose();
        _hookObjectLifetime.Dispose();
        _hookLocationChange.Dispose();
        _hookMoveEnd.Dispose();
    }
}
