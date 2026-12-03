using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Agent;

internal sealed class CanvasAgentIpcServer : IDisposable
{
    public const string DefaultPipeName = "CanvasDesktop.AgentCli";

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Func<CliCommandRequest, CancellationToken, Task<CliCommandResponse>> _handler;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;
    private bool _disposed;

    public CanvasAgentIpcServer(
        CanvasAgentCliDispatcher dispatcher,
        string pipeName = DefaultPipeName)
        : this(
            (dispatcher ?? throw new ArgumentNullException(nameof(dispatcher))).DispatchAsync,
            pipeName)
    {
    }

    public CanvasAgentIpcServer(
        Func<CliCommandRequest, CancellationToken, Task<CliCommandResponse>> handler,
        string pipeName = DefaultPipeName)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        if (string.IsNullOrWhiteSpace(pipeName))
            throw new ArgumentException("Pipe name cannot be empty.", nameof(pipeName));
        _pipeName = pipeName;
    }

    public string PipeName => _pipeName;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_acceptLoop is not null)
            return;

        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token), _cts.Token);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts.Cancel();
        try
        {
            _acceptLoop?.Wait(TimeSpan.FromMilliseconds(500));
        }
        catch
        {
        }
        _cts.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellation)
    {
        PipeSecurity security = CreateCurrentUserPipeSecurity();

        while (!cancellation.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 0,
                    outBufferSize: 0,
                    security);

                await server.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
                NamedPipeServerStream connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected, cancellation), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch
            {
                server?.Dispose();
                if (cancellation.IsCancellationRequested)
                    break;
                try { await Task.Delay(50, cancellation).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken cancellation)
    {
        using (pipe)
        {
            CliCommandResponse response;
            try
            {
                using var reader = new StreamReader(pipe, Utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
                string? line = await reader.ReadLineAsync(cancellation).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(line))
                {
                    response = new CliCommandResponse(false, Error: "Empty IPC request.");
                }
                else
                {
                    CliCommandRequest? request = JsonSerializer.Deserialize<CliCommandRequest>(line, JsonOptions);
                    response = request is null
                        ? new CliCommandResponse(false, Error: "Invalid IPC request payload.")
                        : await _handler(request, cancellation).ConfigureAwait(false);
                }
            }
            catch (JsonException ex)
            {
                response = new CliCommandResponse(false, Error: $"Malformed JSON request: {ex.Message}");
            }
            catch (OperationCanceledException)
            {
                response = new CliCommandResponse(false, Error: "Server shutting down.");
            }
            catch (Exception ex)
            {
                response = new CliCommandResponse(false, Error: ex.Message);
            }

            try
            {
                if (pipe.IsConnected)
                {
                    await using var writer = new StreamWriter(pipe, Utf8NoBom, bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
                    string json = JsonSerializer.Serialize(response, JsonOptions);
                    await writer.WriteLineAsync(json.AsMemory(), cancellation).ConfigureAwait(false);
                    await writer.FlushAsync(cancellation).ConfigureAwait(false);
                }
            }
            catch
            {
            }
        }
    }

    internal static PipeSecurity CreateCurrentUserPipeSecurity()
    {
        var security = new PipeSecurity();
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not null)
        {
            security.AddAccessRule(new PipeAccessRule(
                identity.User,
                PipeAccessRights.FullControl,
                AccessControlType.Allow));
        }
        return security;
    }
}

internal static class CanvasAgentCliClient
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task<CliCommandResponse> SendAsync(
        CliCommandRequest request,
        string pipeName = CanvasAgentIpcServer.DefaultPipeName,
        int timeoutMs = 5000,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(timeoutMs, cancellation).ConfigureAwait(false);

        await using var writer = new StreamWriter(client, Utf8NoBom, bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
        string payload = JsonSerializer.Serialize(request, CanvasAgentIpcServer.JsonOptions);
        await writer.WriteLineAsync(payload.AsMemory(), cancellation).ConfigureAwait(false);
        await writer.FlushAsync(cancellation).ConfigureAwait(false);

        using var reader = new StreamReader(client, Utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        string? line = await reader.ReadLineAsync(cancellation).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(line))
            return new CliCommandResponse(false, Error: "Empty response from CanvasDesktop Agent CLI server.");

        return JsonSerializer.Deserialize<CliCommandResponse>(line, CanvasAgentIpcServer.JsonOptions)
            ?? new CliCommandResponse(false, Error: "Invalid JSON response from CanvasDesktop Agent CLI server.");
    }
}
