using System;

namespace CanvasDesktop.Platform;

// Correlate an actual taskbar click with the shell's subsequent window event.
// Both timestamps use the native 32-bit millisecond clock, including wraparound.
internal sealed class TaskbarSelectionIntent
{
    internal const uint LifetimeMs = 1500;
    private readonly object _gate = new();
    private bool _enabled, _pending;
    public bool NavigateMinimize { get; set; }
    private uint _clickedAt;
    private long _generation;
    private IntPtr _foreground;

    public bool Enabled
    {
        get { lock (_gate) return _enabled; }
        set { lock (_gate) { _enabled = value; _pending = false; } }
    }

    public void Click(uint timestamp, IntPtr foreground)
    {
        lock (_gate)
        {
            if (!_enabled) return;
            _generation++;
            _clickedAt = timestamp; _foreground = foreground; _pending = true;
        }
    }

    public void Cancel() { lock (_gate) _pending = false; }

    public long? PendingGeneration
    {
        get { lock (_gate) return _pending ? _generation : null; }
    }

    public bool IsPending(long generation, uint timestamp)
    {
        lock (_gate) return _pending && _generation == generation && unchecked(timestamp - _clickedAt) <= LifetimeMs;
    }

    public bool TrySelect(IntPtr window, uint timestamp, bool minimizing = false, long? settledGeneration = null)
    {
        lock (_gate)
        {
            if (!_enabled || !_pending || window == IntPtr.Zero
                || unchecked(timestamp - _clickedAt) > LifetimeMs) return false;
            // A poll has no event proving that the user chose the original foreground.
            if (settledGeneration is { } generation && (generation != _generation || window == _foreground)) return false;
            if (minimizing)
            {
                if (window != _foreground) return false;
                // Consume native minimize toggles before fallback focus can claim them.
                if (!NavigateMinimize) { _pending = false; return false; }
            }
            _pending = false;
            return true;
        }
    }

    internal static bool IsTaskbarClass(string name)
        => name is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "TaskListThumbnailWnd";
}
