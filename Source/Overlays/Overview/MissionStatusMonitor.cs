using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Owns the observed Herdr terminal state behind the mission cards: the last
/// snapshot keyed by card, the connection flag, the 5 s refresh timer and the
/// in-flight poll. Extracted from <see cref="OverviewManager"/> so the polling
/// lifecycle has explicit inputs instead of shared partial-class fields.
/// </summary>
internal sealed class MissionStatusMonitor : IDisposable
{
    private readonly Func<IAgentSessionManager> _sessions;
    private readonly Dispatcher _dispatcher;
    private readonly Func<bool> _needsStatus;
    private readonly Func<bool> _timerEnabled;
    private readonly Func<long> _generation;
    private readonly Func<bool> _isDisposed;
    private readonly Action<bool> _observationChanged;

    private Dictionary<Guid, HerdrSessions.Terminal> _terminals = new();
    private System.Windows.Forms.Timer? _timer;
    private CancellationTokenSource? _request;
    private bool _disconnected;
    private bool _disposed;

    internal MissionStatusMonitor(Func<IAgentSessionManager> sessions,
        Dispatcher dispatcher,
        Func<bool> needsStatus,
        Func<bool> timerEnabled,
        Func<long> generation,
        Func<bool> isDisposed,
        Action<bool> observationChanged)
    {
        _sessions = sessions;
        _dispatcher = dispatcher;
        _needsStatus = needsStatus;
        _timerEnabled = timerEnabled;
        _generation = generation;
        _isDisposed = isDisposed;
        _observationChanged = observationChanged;
    }

    internal bool Connected => !_disconnected;

    internal HerdrSessions.Terminal? TerminalFor(Guid cardId) =>
        _terminals.TryGetValue(cardId, out var terminal) ? terminal : null;

    internal bool IsLive(Guid cardId) =>
        _terminals.TryGetValue(cardId, out var terminal) && terminal.IsLive;

    /// <summary>Records a terminal reported by a runtime command.</summary>
    internal void Observe(Guid cardId, HerdrSessions.Terminal terminal)
    {
        _terminals[cardId] = terminal;
        _disconnected = false;
    }

    internal void Remove(Guid cardId) => _terminals.Remove(cardId);

    internal void Clear() => _terminals.Clear();

    /// <summary>Starts, stops or polls the timer according to the current canvas mode.</summary>
    internal void Update()
    {
        if (_disposed || _isDisposed()) return;
        if (_timer == null)
        {
            _timer = new() { Interval = 5000 };
            _timer.Tick += (_, _) => Refresh();
        }
        _timer.Enabled = _timerEnabled();
        if (_timer.Enabled) Refresh();
    }

    internal void StopTimer() => _timer?.Stop();

    /// <summary>Requests one snapshot; coalesces while a poll is already in flight.</summary>
    internal void Refresh()
    {
        if (_disposed || _isDisposed() || _request != null || !_needsStatus()) return;
        var request = new CancellationTokenSource();
        _request = request;
        _ = _dispatcher.InvokeAsync(() => PollAsync(request));
    }

    private async Task PollAsync(CancellationTokenSource request)
    {
        long generation = _generation();
        Dictionary<Guid, HerdrSessions.Terminal>? observed = null;
        try
        {
            request.Token.ThrowIfCancellationRequested();
            var sessions = _sessions();
            observed = await Task.Run(() => sessions.Snapshot(request.Token), request.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) { }
        finally
        {
            _request = null;
            request.Dispose();
        }
        if (_disposed || _isDisposed() || !_needsStatus()) return;
        if (generation != _generation())
        {
            Refresh();
            return;
        }
        if (observed != null) _terminals = observed;
        _disconnected = observed == null;
        _observationChanged(observed != null);
    }

    public void Dispose()
    {
        _disposed = true;
        _request?.Cancel();
        _timer?.Dispose();
        _timer = null;
    }
}
