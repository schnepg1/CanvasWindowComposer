using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Ai.Guidian;

public enum GuidianConnectionState
{
    Disconnected,
    Connecting,
    Loading,
    Ready,
    Expired,
    Error
}

/// <summary>Everything the widget and the connection panel render, with no UI types.</summary>
public sealed record GuidianSnapshot(
    GuidianConnectionState State,
    GuidianAccount? Account = null,
    GuidianFocus? Focus = null,
    string? Message = null,
    bool IsStale = false,
    DateTimeOffset? RefreshedAt = null)
{
    public bool IsConnected => State == GuidianConnectionState.Ready;
}

/// <summary>
/// Owns the Guidian connection: discovery, stored-credential restore, authorization, MCP session,
/// focus refresh and disconnect. There is no refresh grant, so an expired token always means a
/// new authorization; nothing is retried with the old token.
/// </summary>
public sealed class GuidianSession : IDisposable
{
    private readonly HttpClient _http;
    private readonly IGuidianCredentialStore _store;
    private readonly Action<Uri> _openBrowser;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();

    private GuidianMetadata? _metadata;
    private GuidianCredential? _credential;
    private IGuidianMcp? _mcp;
    private string? _mcpAccessToken;
    private GuidianSnapshot _snapshot = new(GuidianConnectionState.Disconnected);
    private bool _disposed;

    public GuidianSession(HttpClient http, IGuidianCredentialStore store, Action<Uri> openBrowser,
        GuidianOptions? options = null)
    {
        _http = http;
        _store = store;
        _openBrowser = openBrowser;
        Options = options ?? new GuidianOptions();
    }

    public GuidianOptions Options { get; }

    public GuidianSnapshot Snapshot
    {
        get
        {
            lock (_sync) return _snapshot;
        }
    }

    public event Action<GuidianSnapshot>? StateChanged;

    public bool IsBusy => _gate.CurrentCount == 0;

    /// <summary>True when a usable credential is stored, so the session can restore without a browser.</summary>
    public bool HasStoredCredential
    {
        get
        {
            GuidianCredential? credential = SafeLoad();
            return credential != null
                && string.Equals(credential.Issuer, Options.Issuer, StringComparison.Ordinal)
                && !credential.IsExpired(DateTimeOffset.UtcNow);
        }
    }

    public async Task ConnectAsync(CancellationToken cancellation)
    {
        if (_disposed || !await TryEnterAsync(cancellation).ConfigureAwait(false)) return;
        try
        {
            Publish(Snapshot with { State = GuidianConnectionState.Connecting, Message = null, IsStale = false });
            GuidianMetadata metadata = await EnsureMetadataAsync(cancellation).ConfigureAwait(false);
            GuidianCredential credential = await EnsureCredentialAsync(metadata, cancellation).ConfigureAwait(false);
            await LoadAsync(metadata, credential, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Publish(Snapshot with
            {
                State = GuidianConnectionState.Disconnected,
                Message = "Guidian connection was cancelled."
            });
        }
        catch (GuidianSessionExpiredException ex)
        {
            await ExpireAsync().ConfigureAwait(false);
            Publish(Failure(GuidianConnectionState.Expired, ex.Message));
        }
        catch (AiConnectionException ex)
        {
            Publish(Failure(GuidianConnectionState.Error, ex.Message));
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            Publish(Failure(GuidianConnectionState.Error, "Guidian is unreachable. Check your connection and try again."));
        }
        finally
        {
            Release();
        }
    }

    /// <summary>Reconnects from the stored credential when one exists; otherwise the panel starts sign-in.</summary>
    public async Task RefreshAsync(CancellationToken cancellation)
    {
        if (_disposed) return;
        GuidianSnapshot current = Snapshot;
        if (current.State == GuidianConnectionState.Disconnected)
        {
            if (HasStoredCredential) await ConnectAsync(cancellation).ConfigureAwait(false);
            return;
        }
        if (current.State == GuidianConnectionState.Expired) return;
        if (!await TryEnterAsync(cancellation).ConfigureAwait(false)) return;
        try
        {
            Publish(current with { State = GuidianConnectionState.Loading, Message = null });
            GuidianMetadata metadata = await EnsureMetadataAsync(cancellation).ConfigureAwait(false);
            GuidianCredential credential = await EnsureCredentialAsync(metadata, cancellation).ConfigureAwait(false);
            await LoadAsync(metadata, credential, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Publish(current);
        }
        catch (GuidianSessionExpiredException ex)
        {
            await ExpireAsync().ConfigureAwait(false);
            Publish(Failure(GuidianConnectionState.Expired, ex.Message));
        }
        catch (AiConnectionException ex)
        {
            Publish(Failure(GuidianConnectionState.Error, ex.Message));
        }
        catch (Exception ex) when (IsTransportFailure(ex))
        {
            Publish(Failure(GuidianConnectionState.Error, "Guidian is unreachable. Check your connection and try again."));
        }
        finally
        {
            Release();
        }
    }

    /// <summary>Revokes when possible, always clears the stored credential and ends the MCP session.</summary>
    public async Task DisconnectAsync(CancellationToken cancellation)
    {
        if (_disposed) return;
        GuidianMetadata? metadata = _metadata;
        GuidianCredential? credential = _credential ?? SafeLoad();
        if (metadata != null && credential != null)
        {
            try
            {
                await new GuidianAuth(_http, _store, _openBrowser)
                    .RevokeAsync(metadata, credential, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (AiConnectionException) { }
            catch (HttpRequestException) { }
        }

        IGuidianMcp? mcp = _mcp;
        _mcp = null;
        _mcpAccessToken = null;
        if (mcp != null)
        {
            try
            {
                await mcp.EndSessionAsync(cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (AiConnectionException) { }
            await mcp.DisposeAsync().ConfigureAwait(false);
        }

        _credential = null;
        _metadata = null;
        SafeClear();
        Publish(new GuidianSnapshot(GuidianConnectionState.Disconnected, Message: "Disconnected from Guidian."));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        IGuidianMcp? mcp = _mcp;
        _mcp = null;
        _mcpAccessToken = null;
        if (mcp != null) _ = mcp.DisposeAsync();
        _gate.Dispose();
    }

    private async Task LoadAsync(GuidianMetadata metadata, GuidianCredential credential, CancellationToken cancellation)
    {
        IGuidianMcp mcp = await EnsureMcpAsync(metadata, credential, cancellation).ConfigureAwait(false);
        GuidianFocusResult result = await new GuidianFocusService(mcp).LoadAsync(cancellation).ConfigureAwait(false);

        if (!string.Equals(credential.Subject, result.Account.UserId, StringComparison.Ordinal))
        {
            credential = credential with { Subject = result.Account.UserId };
            _credential = credential;
            SafeSave(credential);
        }

        Publish(new GuidianSnapshot(GuidianConnectionState.Ready, result.Account, result.Focus,
            Message: null, IsStale: false, RefreshedAt: DateTimeOffset.UtcNow));
    }

    private async Task<GuidianMetadata> EnsureMetadataAsync(CancellationToken cancellation)
    {
        return _metadata ??= await GuidianDiscovery.DiscoverAsync(_http, Options, cancellation).ConfigureAwait(false);
    }

    private async Task<GuidianCredential> EnsureCredentialAsync(GuidianMetadata metadata, CancellationToken cancellation)
    {
        GuidianCredential? stored = _credential ?? SafeLoad();
        if (stored != null && string.Equals(stored.Issuer, Options.Issuer, StringComparison.Ordinal)
            && !stored.IsExpired(DateTimeOffset.UtcNow))
        {
            _credential = stored;
            return stored;
        }

        // A client id belongs to the issuer that registered it, so another issuer's id is never reused.
        GuidianCredential? known = stored != null && string.Equals(stored.Issuer, Options.Issuer, StringComparison.Ordinal)
            ? stored
            : null;
        GuidianCredential credential = await new GuidianAuth(_http, _store, _openBrowser)
            .AuthorizeAsync(Options, metadata, known?.ClientId, known?.RedirectUri, cancellation).ConfigureAwait(false);
        _credential = credential;
        return credential;
    }

    private async Task<IGuidianMcp> EnsureMcpAsync(GuidianMetadata metadata, GuidianCredential credential,
        CancellationToken cancellation)
    {
        if (_mcp != null && string.Equals(_mcpAccessToken, credential.AccessToken, StringComparison.Ordinal))
            return _mcp;

        if (_mcp != null)
        {
            IGuidianMcp previous = _mcp;
            _mcp = null;
            await previous.DisposeAsync().ConfigureAwait(false);
        }

        var session = new GuidianMcpSession(_http, new Uri(metadata.Resource), credential.AccessToken);
        await session.InitializeAsync(cancellation).ConfigureAwait(false);
        _mcp = session;
        _mcpAccessToken = credential.AccessToken;
        return session;
    }

    /// <summary>
    /// Guidian rejected the token, so it is dropped. There is no refresh grant, and keeping it would
    /// make the next Connect replay the rejected token instead of starting a fresh sign-in.
    /// </summary>
    private async Task ExpireAsync()
    {
        _credential = null;
        _mcpAccessToken = null;
        IGuidianMcp? mcp = _mcp;
        _mcp = null;
        SafeClear();
        if (mcp != null) await mcp.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>Keeps the last account and focus visible, but marks them stale until the next success.</summary>
    private GuidianSnapshot Failure(GuidianConnectionState state, string message)
        => Snapshot with { State = state, Message = message, IsStale = Snapshot.Focus != null };

    private void Publish(GuidianSnapshot snapshot)
    {
        lock (_sync) _snapshot = snapshot;
        StateChanged?.Invoke(snapshot);
    }

    private async Task<bool> TryEnterAsync(CancellationToken cancellation)
    {
        try
        {
            return await _gate.WaitAsync(0, cancellation).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private void Release()
    {
        try { _gate.Release(); }
        catch (ObjectDisposedException) { }
    }

    private static bool IsTransportFailure(Exception exception)
        => exception is HttpRequestException or IOException or JsonException or TaskCanceledException or InvalidDataException;

    private GuidianCredential? SafeLoad()
    {
        try { return _store.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Security.Cryptography.CryptographicException) { return null; }
    }

    private void SafeSave(GuidianCredential credential)
    {
        try { _store.Save(credential); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Security.Cryptography.CryptographicException) { }
    }

    private void SafeClear()
    {
        try { _store.Clear(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or System.Security.Cryptography.CryptographicException) { }
    }
}
