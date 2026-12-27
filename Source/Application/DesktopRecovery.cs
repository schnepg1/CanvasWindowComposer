using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;

namespace CanvasDesktop.Hosting;

internal sealed record RecoveryWindow(long Handle, uint ProcessId);

internal sealed class RecoveryJournal
{
    public int OwnerProcessId { get; set; }
    public long OwnerStartUtcTicks { get; set; }
    public RecoveryWindow[] Windows { get; set; } = Array.Empty<RecoveryWindow>();
}

/// <summary>Persists the windows Canvas has moved so a separate process can recover them after a crash or hang.</summary>
internal sealed class DesktopRecoveryJournal
{
    private const string SessionFileName = "session.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public string FilePath { get; }

    public DesktopRecoveryJournal(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CanvasWindowComposer", "Recovery");
        FilePath = Path.Combine(directory, SessionFileName);
    }

    public void Write(int ownerProcessId, long ownerStartUtcTicks, IReadOnlyDictionary<IntPtr, uint> windows)
    {
        var journal = new RecoveryJournal
        {
            OwnerProcessId = ownerProcessId,
            OwnerStartUtcTicks = ownerStartUtcTicks,
            Windows = windows.Where(p => p.Key != IntPtr.Zero && p.Value != 0)
                .Select(p => new RecoveryWindow(p.Key.ToInt64(), p.Value)).ToArray()
        };
        string? directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(journal, JsonOptions));
        File.Move(temp, FilePath, overwrite: true);
    }

    public RecoveryJournal? TryRead()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var journal = JsonSerializer.Deserialize<RecoveryJournal>(File.ReadAllText(FilePath), JsonOptions);
            if (journal == null || journal.OwnerProcessId <= 0) return null;
            journal.Windows ??= Array.Empty<RecoveryWindow>();
            return journal;
        }
        catch (Exception ex)
        {
            DesktopRecovery.Log("Could not read recovery journal: " + ex.Message);
            return null;
        }
    }

    public void Delete()
    {
        try { File.Delete(FilePath); } catch { }
    }
}

/// <summary>
/// Separate-process recovery for a hung or crashed Canvas session. It never depends on
/// Canvas's UI thread, so it works when the message loop is blocked or the process dies.
/// </summary>
internal static class DesktopRecovery
{
    internal const string WatchdogArgument = "--watchdog";
    private const int WatchdogHangTimeoutMs = 15000;
    private const int WatchdogPollMs = 400;

    internal static string HeartbeatName(int pid) => $"CanvasDesktop_Heartbeat_{pid}";
    internal static string StopName(int pid) => $"CanvasDesktop_WatchdogStop_{pid}";

    internal static EventWaitHandle CreateHeartbeat(int pid)
        => new(false, EventResetMode.AutoReset, HeartbeatName(pid));

    internal static EventWaitHandle CreateStopSignal(int pid)
        => new(false, EventResetMode.ManualReset, StopName(pid));

    internal static void Log(string message) => TrayApp.TryLog("[Recovery] " + message);

    /// <summary>Called by a new Canvas process when --exit waits too long for the old instance.</summary>
    internal static void RecoverStalledInstance()
    {
        var journal = new DesktopRecoveryJournal();
        if (!File.Exists(journal.FilePath)) return;
        Log("Forced recovery after waiting for Canvas to exit.");
        RecoverAndTerminate(journal, "stalled exit");
    }

    private static void RecoverAndTerminate(DesktopRecoveryJournal store, string reason)
    {
        var journal = store.TryRead();
        if (journal == null) { store.Delete(); return; }
        Log($"{reason}: owner pid {journal.OwnerProcessId}, {journal.Windows.Length} tracked window(s).");
        if (TryGetSameProcess(journal.OwnerProcessId, journal.OwnerStartUtcTicks, out var owner))
        {
            using (owner)
            {
                try { if (!owner.HasExited) owner.Kill(); }
                catch (Exception ex) { Log($"Could not terminate owner pid {journal.OwnerProcessId}: {ex.Message}"); }
                try { owner.WaitForExit(3000); } catch { }
            }
            Log($"Terminated unresponsive Canvas pid {journal.OwnerProcessId}.");
        }
        RestoreJournalEntries(journal);
        store.Delete();
    }

    private static void RestoreJournalEntries(RecoveryJournal journal)
    {
        if (journal.Windows.Length == 0) return;
        var screens = Screen.AllScreens
            .Select(s => (s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height))
            .ToArray();
        int restored = 0, skipped = 0;
        foreach (var entry in journal.Windows)
        {
            try
            {
                if (RestoreWindow(entry, screens)) restored++;
                else skipped++;
            }
            catch (Exception ex)
            {
                skipped++;
                Log($"Could not restore window 0x{entry.Handle:X} (pid {entry.ProcessId}): {ex.Message}");
            }
        }
        Log($"Desktop recovery finished: restored {restored}, skipped {skipped}.");
    }

    private static bool RestoreWindow(RecoveryWindow entry, IReadOnlyList<(int x, int y, int w, int h)> screens)
    {
        var handle = new IntPtr(entry.Handle);
        if (handle == IntPtr.Zero || !PInvoke.IsWindow((HWND)handle)) return false;
        var hwnd = (HWND)handle;
        PInvoke.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid != entry.ProcessId) return false;

        // Clear any Canvas clip region even when the window's normal bounds are already on a screen.
        PInvoke.SetWindowRgn(hwnd, (HRGN)IntPtr.Zero, true);

        var before = GetNormalRect(handle);
        if (before.W <= 0 || before.H <= 0) return false;
        var target = DesktopViewport.Fit(before, screens);
        if (target == before) return false;

        int style = PInvoke.GetWindowLong(hwnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        var state = (style & (int)WINDOW_STYLE.WS_MINIMIZE) != 0 ? WindowState.Minimized
            : (style & (int)WINDOW_STYLE.WS_MAXIMIZE) != 0 ? WindowState.Maximized : WindowState.Normal;

        ApplyPlacement(handle, target, state);
        var actual = GetNormalRect(handle);
        if (DesktopViewport.Fit(actual, screens) != actual)
        {
            // Some applications ignore one native placement call; retry with the alternate path once.
            ApplyAlternate(handle, target, state);
        }
        return true;
    }

    private static void ApplyPlacement(IntPtr handle, WindowRect rect, WindowState state)
    {
        if (state == WindowState.Normal)
        {
            PInvoke.SetWindowPos((HWND)handle, HWND.Null, rect.X, rect.Y, rect.W, rect.H,
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            return;
        }
        SetPlacement(handle, rect, state);
    }

    private static void ApplyAlternate(IntPtr handle, WindowRect rect, WindowState state)
    {
        if (state == WindowState.Normal)
        {
            SetPlacement(handle, rect, WindowState.Normal);
            return;
        }
        PInvoke.SetWindowPos((HWND)handle, HWND.Null, rect.X, rect.Y, rect.W, rect.H,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    private static void SetPlacement(IntPtr handle, WindowRect rect, WindowState state)
    {
        var screen = Screen.FromRectangle(new System.Drawing.Rectangle(rect.X, rect.Y, rect.W, rect.H));
        int dx = screen.WorkingArea.X - screen.Bounds.X, dy = screen.WorkingArea.Y - screen.Bounds.Y;
        var placement = new WINDOWPLACEMENT
        {
            length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>()
        };
        if (!PInvoke.GetWindowPlacement((HWND)handle, ref placement)) return;
        placement.showCmd = state == WindowState.Maximized ? SHOW_WINDOW_CMD.SW_SHOWMAXIMIZED
            : state == WindowState.Minimized ? SHOW_WINDOW_CMD.SW_SHOWMINNOACTIVE : SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE;
        placement.rcNormalPosition = new RECT
        {
            left = rect.X - dx, top = rect.Y - dy,
            right = rect.X + rect.W - dx, bottom = rect.Y + rect.H - dy
        };
        PInvoke.SetWindowPlacement((HWND)handle, placement);
    }

    private static WindowRect GetNormalRect(IntPtr handle)
    {
        var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!PInvoke.GetWindowPlacement((HWND)handle, ref placement))
        {
            PInvoke.GetWindowRect((HWND)handle, out RECT fallback);
            return new WindowRect(fallback.left, fallback.top,
                fallback.right - fallback.left, fallback.bottom - fallback.top);
        }
        var screen = Screen.FromHandle(handle);
        var r = placement.rcNormalPosition;
        return new WindowRect(r.left + screen.WorkingArea.X - screen.Bounds.X,
            r.top + screen.WorkingArea.Y - screen.Bounds.Y,
            r.right - r.left, r.bottom - r.top);
    }

    private static bool TryGetSameProcess(int pid, long expectedStartTicks, out Process process)
    {
        process = null!;
        if (pid <= 0) return false;
        try
        {
            var candidate = Process.GetProcessById(pid);
            if (candidate.HasExited) { candidate.Dispose(); return false; }
            if (expectedStartTicks != 0)
            {
                long actual = candidate.StartTime.ToUniversalTime().Ticks;
                if (Math.Abs(actual - expectedStartTicks) > TimeSpan.TicksPerSecond)
                {
                    candidate.Dispose();
                    return false;
                }
            }
            process = candidate;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSameProcessAlive(int pid, long expectedStartTicks)
    {
        if (!TryGetSameProcess(pid, expectedStartTicks, out var process)) return false;
        process.Dispose();
        return true;
    }

    internal static int RunWatchdog(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out int pid) || pid <= 0) return 2;
        var store = new DesktopRecoveryJournal();
        EventWaitHandle? heartbeat = null;
        EventWaitHandle? stop = null;
        try
        {
            // The parent creates both events before starting us; retry briefly in case of startup ordering.
            for (int attempt = 0; attempt < 50 && heartbeat == null; attempt++)
            {
                EventWaitHandle.TryOpenExisting(HeartbeatName(pid), out heartbeat);
                if (heartbeat == null) Thread.Sleep(50);
            }
            EventWaitHandle.TryOpenExisting(StopName(pid), out stop);

            long startTicks = 0;
            try
            {
                using var parent = Process.GetProcessById(pid);
                startTicks = parent.StartTime.ToUniversalTime().Ticks;
            }
            catch { /* Parent died before we could inspect it; crash recovery still runs. */ }

            while (true)
            {
                if (stop?.WaitOne(0) == true) return 0;
                if (!IsSameProcessAlive(pid, startTicks)) break;

                if (heartbeat != null)
                {
                    int signal = stop != null
                        ? WaitHandle.WaitAny(new WaitHandle[] { heartbeat, stop }, WatchdogHangTimeoutMs)
                        : heartbeat.WaitOne(WatchdogHangTimeoutMs) ? 0 : WaitHandle.WaitTimeout;
                    if (signal == 1) return 0; // Stop signalled: clean exit.
                    if (signal == 0) continue; // Heartbeat: UI thread is responsive.
                    if (stop?.WaitOne(0) == true) return 0;
                    if (!IsSameProcessAlive(pid, startTicks)) break;
                    Log($"Canvas pid {pid} stopped responding for {WatchdogHangTimeoutMs / 1000}s. Recovering desktop and terminating it.");
                    RecoverAndTerminate(store, "watchdog hang recovery");
                    return 0;
                }
                Thread.Sleep(WatchdogPollMs);
            }

            if (stop?.WaitOne(0) == true) return 0;
            Log($"Canvas pid {pid} exited unexpectedly. Recovering desktop.");
            RestoreJournalFromCrash(store);
            return 0;
        }
        catch (Exception ex)
        {
            Log("Watchdog failed: " + ex);
            return 1;
        }
        finally
        {
            heartbeat?.Dispose();
            stop?.Dispose();
        }
    }

    private static void RestoreJournalFromCrash(DesktopRecoveryJournal store)
    {
        var journal = store.TryRead();
        if (journal == null) return;
        Log($"Crash recovery: {journal.Windows.Length} tracked window(s).");
        RestoreJournalEntries(journal);
        store.Delete();
    }
}

/// <summary>Owns the Canvas-side heartbeat, journal writes and watchdog process for one session.</summary>
internal sealed class DesktopSessionGuard : IDisposable
{
    private readonly WindowManager _wm;
    private readonly DesktopRecoveryJournal _journal;
    private readonly EventWaitHandle _heartbeat;
    private readonly EventWaitHandle _stop;
    private Process? _watchdog;
    private readonly int _pid = Environment.ProcessId;
    private readonly long _startTicks = Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
    private bool _dirty = true;
    private bool _disposed;

    internal DesktopSessionGuard(WindowManager wm, DesktopRecoveryJournal? journal = null, bool startWatchdog = true)
    {
        _wm = wm;
        _journal = journal ?? new DesktopRecoveryJournal();
        _heartbeat = DesktopRecovery.CreateHeartbeat(_pid);
        _stop = DesktopRecovery.CreateStopSignal(_pid);
        _wm.DesktopRestoreSetChanged += OnRestoreSetChanged;
        WriteJournal();
        if (startWatchdog) StartWatchdog();
    }

    private void OnRestoreSetChanged() => _dirty = true;

    internal void Heartbeat()
    {
        if (_disposed) return;
        try { _heartbeat.Set(); } catch { }
        if (!_dirty) return;
        _dirty = false;
        WriteJournal();
    }

    private void WriteJournal()
    {
        try { _journal.Write(_pid, _startTicks, _wm.DesktopRestoreWindows); }
        catch (Exception ex) { DesktopRecovery.Log("Could not write recovery journal: " + ex.Message); }
    }

    private void StartWatchdog()
    {
        try
        {
            string? executable = Environment.ProcessPath;
            if (string.IsNullOrEmpty(executable)) return;
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            start.ArgumentList.Add(DesktopRecovery.WatchdogArgument);
            start.ArgumentList.Add(_pid.ToString());
            _watchdog = Process.Start(start);
        }
        catch (Exception ex)
        {
            DesktopRecovery.Log("Could not start recovery watchdog: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wm.DesktopRestoreSetChanged -= OnRestoreSetChanged;
        try { _stop.Set(); } catch { }
        try { _journal.Delete(); } catch { }
        try
        {
            if (_watchdog != null && !_watchdog.HasExited) _watchdog.WaitForExit(1000);
        }
        catch { }
        _watchdog?.Dispose();
        _heartbeat.Dispose();
        _stop.Dispose();
    }
}
