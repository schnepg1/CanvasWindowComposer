using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.Ai;

namespace CanvasDesktop.Agent;

/// <summary>
/// The production transcript source: one Herdr bridge process per open pane, the
/// same transport the WebView2 terminal uses. The attach history is folded into a
/// collapsed entry by the engine; there is no second transport for prompts.
/// </summary>
internal sealed class HerdrChatTranscriptSource : IChatTranscriptSource
{
    private const int AttachColumns = 120;
    private const int AttachRows = 40;

    private readonly IAgentSessionManager _herdr;
    private readonly Guid _card;
    private readonly ChatTranscriptEngine _engine;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _attachGate = new(1, 1);
    private readonly Func<bool, CancellationToken, Task<IChatTransport>> _connect;
    private CancellationTokenSource? _attachment;
    private IChatTransport? _connection;
    private int _attached;
    private int _observing;
    private bool _disposed;

    public HerdrChatTranscriptSource(IAgentSessionManager herdr, Guid card, ChatTranscriptEngine? engine = null,
        Func<bool, CancellationToken, Task<IChatTransport>>? connect = null)
    {
        _herdr = herdr;
        _card = card;
        _engine = engine ?? new ChatTranscriptEngine();
        _connect = connect ?? (async (observe, token) => new TerminalTransport(await HerdrTerminalConnection
            .Connect(HerdrSessions.FindExecutable(), card, observe, AttachColumns, AttachRows, token)
            .ConfigureAwait(false)));
    }

    public ChatTranscriptEngine Engine => _engine;
    public event Action? Changed;
    public event Action<string>? StatusChanged;
    public bool IsAttached => Volatile.Read(ref _attached) != 0;
    public bool IsObserving => Volatile.Read(ref _observing) != 0;

    public async Task Attach(bool observe, CancellationToken cancellation = default)
    {
        if (_disposed) return;
        var attachment = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellation);
        var previous = Interlocked.Exchange(ref _attachment, attachment);
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }
        var token = attachment.Token;
        IChatTransport? connection = null;
        bool entered = false;
        bool streamEstablished = false;
        try
        {
            await _attachGate.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            var terminal = await _herdr.Find(_card, token).ConfigureAwait(false);
            if (terminal is not { IsLive: true })
                throw new InvalidOperationException("This agent has no live terminal.");

            _engine.BeginHistory();
            connection = await _connect(observe, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Interlocked.Exchange(ref _connection, connection);
            token.ThrowIfCancellationRequested();
            Volatile.Write(ref _observing, observe ? 1 : 0);
            Volatile.Write(ref _attached, 1);
            streamEstablished = true;
            StatusChanged?.Invoke(observe ? "Watching live" : "Chat ready");
            Changed?.Invoke();

            await connection.Pump(
                bytes =>
                {
                    _engine.Feed(bytes);
                    Changed?.Invoke();
                    return Task.CompletedTask;
                },
                (cols, rows) =>
                {
                    // The live terminal grid tells the screen model where cursor rows land.
                    _engine.SetGrid(cols, rows);
                    return Task.CompletedTask;
                },
                token).ConfigureAwait(false);
            if (!token.IsCancellationRequested)
            {
                _engine.Complete();
                _engine.AppendSystem("Detached");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException
            or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException
            or JsonException or KeyNotFoundException or ArgumentException)
        {
            if (!token.IsCancellationRequested)
            {
                if (streamEstablished) _engine.Complete();
                string message = ex is EndOfStreamException
                    || ex.Message.Contains("beyond the end of the stream", StringComparison.OrdinalIgnoreCase)
                    ? "The agent terminal was stopped."
                    : ex.Message;
                _engine.AppendSystem(message);
                StatusChanged?.Invoke(message);
            }
        }
        finally
        {
            if (entered)
            {
                Volatile.Write(ref _attached, 0);
                if (connection != null)
                    Interlocked.CompareExchange(ref _connection, null, connection);
                connection?.Dispose();
                _attachGate.Release();
            }
            Interlocked.CompareExchange(ref _attachment, null, attachment);
            try { attachment.Dispose(); } catch { }
            Changed?.Invoke();
        }
    }

    public async Task SendAsync(string text, CancellationToken cancellation = default)
    {
        if (_disposed) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellation);
        var token = linked.Token;
        try
        {
            var terminal = await _herdr.Find(_card, token).ConfigureAwait(false);
            if (terminal is not { IsLive: true } || terminal.SessionKey is not { } key)
            {
                _engine.AppendSystem("This agent has no live terminal.");
                Changed?.Invoke();
                return;
            }

            _engine.NoteSentPrompt(text);
            Changed?.Invoke();
            var result = await _herdr.SendToLiveAgent(_card, key, text, token).ConfigureAwait(false);
            _engine.MarkSendResult(Map(result.Status), result.Message);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _engine.MarkSendResult(ChatDelivery.Cancelled);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException
            or System.ComponentModel.Win32Exception or JsonException)
        {
            _engine.MarkSendResult(ChatDelivery.Rejected, ex.Message);
        }
        finally
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Sends the terminal interrupt only when this pane owns the session. A watch-only
    /// pane never writes to the PTY, so Stop is disabled there.
    /// </summary>
    public async Task CancelAsync(CancellationToken cancellation = default)
    {
        if (_disposed) return;
        var connection = _connection;
        if (connection is not { IsObserver: false }) return;
        try
        {
            await connection.Send([0x03], cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
        _engine.Cancel();
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_disposed) return;
        _engine.Reset();
        Changed?.Invoke();
    }

    public void Disconnect()
    {
        if (_disposed) return;
        Volatile.Write(ref _attached, 0);
        DetachTransport(recordDetached: true);
        StatusChanged?.Invoke("The agent terminal was stopped.");
        Changed?.Invoke();
    }

    private void DetachTransport(bool recordDetached)
    {
        var connection = Interlocked.Exchange(ref _connection, null);
        try { Volatile.Read(ref _attachment)?.Cancel(); } catch (ObjectDisposedException) { }
        connection?.Dispose();
        if (recordDetached) _engine.AppendSystem("Detached");
    }

    private static ChatDelivery Map(AgentDeliveryStatus status) => status switch
    {
        AgentDeliveryStatus.Accepted => ChatDelivery.Accepted,
        AgentDeliveryStatus.Rejected => ChatDelivery.Rejected,
        AgentDeliveryStatus.Unconfirmed => ChatDelivery.Unconfirmed,
        AgentDeliveryStatus.TooLarge => ChatDelivery.TooLarge,
        AgentDeliveryStatus.Cancelled => ChatDelivery.Cancelled,
        AgentDeliveryStatus.Busy => ChatDelivery.Busy,
        AgentDeliveryStatus.ConfirmationRequired => ChatDelivery.ConfirmationRequired,
        AgentDeliveryStatus.SessionUnavailable => ChatDelivery.SessionUnavailable,
        _ => ChatDelivery.None
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref _attached, 0);
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        var connection = Interlocked.Exchange(ref _connection, null);
        connection?.Dispose();
        _lifetime.Dispose();
    }

    internal interface IChatTransport : IDisposable
    {
        bool IsObserver { get; }
        Task Pump(Func<byte[], Task> output, Func<int, int, Task> resized, CancellationToken cancellation);
        Task Send(byte[] bytes, CancellationToken cancellation);
    }

    private sealed class TerminalTransport(HerdrTerminalConnection connection) : IChatTransport
    {
        public bool IsObserver => connection.IsObserver;
        public Task Pump(Func<byte[], Task> output, Func<int, int, Task> resized, CancellationToken cancellation)
            => connection.Pump(output, resized, cancellation);
        public Task Send(byte[] bytes, CancellationToken cancellation) => connection.Send(bytes, cancellation);
        public void Dispose() => connection.Dispose();
    }
}
