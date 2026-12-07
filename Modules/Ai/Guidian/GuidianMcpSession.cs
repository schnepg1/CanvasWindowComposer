using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Ai.Guidian;

/// <summary>The MCP surface the focus service depends on, kept small so tests can fake it.</summary>
public interface IGuidianMcp : IAsyncDisposable
{
    Task InitializeAsync(CancellationToken cancellation);
    Task<IReadOnlyList<string>> ListToolsAsync(CancellationToken cancellation);
    Task<JsonDocument> CallToolAsync(string name, IReadOnlyDictionary<string, object?> arguments, CancellationToken cancellation);
    Task EndSessionAsync(CancellationToken cancellation);
}

/// <summary>
/// Guidian MCP over Streamable HTTP. The protocol version is whatever the server negotiates, the
/// session id is kept for every later request, and responses may be JSON or text/event-stream.
/// </summary>
public sealed class GuidianMcpSession : IGuidianMcp
{
    internal const string InitialProtocolVersion = "2025-06-18";
    private const int MaximumBodyBytes = 4 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _accessToken;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _sessionId;
    private string _protocolVersion = InitialProtocolVersion;
    private string[]? _tools;
    private int _nextId;
    private bool _initialized;

    public GuidianMcpSession(HttpClient http, Uri endpoint, string accessToken)
    {
        _http = http;
        _endpoint = endpoint;
        _accessToken = accessToken;
    }

    internal string? SessionId => _sessionId;
    internal string ProtocolVersion => _protocolVersion;

    public async Task InitializeAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            using JsonDocument response = await RequestAsync("initialize", new Dictionary<string, object?>
            {
                ["protocolVersion"] = _protocolVersion,
                ["capabilities"] = new Dictionary<string, object?>(),
                ["clientInfo"] = new Dictionary<string, object?>
                {
                    ["name"] = "CanvasWindowComposer",
                    ["version"] = "1.0.0"
                }
            }, notification: false, cancellation).ConfigureAwait(false)
                ?? throw new AiConnectionException("Guidian MCP did not answer the initialize request.");

            if (response.RootElement.TryGetProperty("result", out JsonElement result)
                && result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("protocolVersion", out JsonElement version)
                && version.ValueKind == JsonValueKind.String
                && version.GetString() is { Length: > 0 and <= 64 } negotiated)
                _protocolVersion = negotiated;

            await RequestAsync("notifications/initialized", null, notification: true, cancellation).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> ListToolsAsync(CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_tools != null) return _tools;
            using JsonDocument response = await RequestAsync("tools/list", new Dictionary<string, object?>(), false, cancellation)
                .ConfigureAwait(false) ?? throw new AiConnectionException("Guidian MCP did not list its tools.");

            var names = new List<string>();
            if (response.RootElement.TryGetProperty("result", out JsonElement result)
                && result.ValueKind == JsonValueKind.Object
                && result.TryGetProperty("tools", out JsonElement tools) && tools.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement tool in tools.EnumerateArray())
                {
                    if (tool.ValueKind != JsonValueKind.Object) continue;
                    if (tool.TryGetProperty("name", out JsonElement name) && name.ValueKind == JsonValueKind.String
                        && name.GetString() is { Length: > 0 and <= 128 } value)
                        names.Add(value);
                }
            }
            _tools = names.ToArray();
            return _tools;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<JsonDocument> CallToolAsync(string name, IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            using JsonDocument response = await RequestAsync("tools/call", new Dictionary<string, object?>
            {
                ["name"] = name,
                ["arguments"] = arguments
            }, notification: false, cancellation).ConfigureAwait(false)
                ?? throw new AiConnectionException($"Guidian MCP did not answer the {name} request.");

            if (!response.RootElement.TryGetProperty("result", out JsonElement result) || result.ValueKind != JsonValueKind.Object)
                throw new AiConnectionException($"Guidian returned no result for {name}.");

            if (result.TryGetProperty("isError", out JsonElement isError) && isError.ValueKind == JsonValueKind.True)
                throw new AiConnectionException(FirstText(result) is { Length: > 0 } error
                    ? $"Guidian reported: {Sanitize(error)}"
                    : $"Guidian reported that {name} failed.");

            if (result.TryGetProperty("content", out JsonElement content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in content.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (item.TryGetProperty("type", out JsonElement type) && type.ValueKind == JsonValueKind.String
                        && !string.Equals(type.GetString(), "text", StringComparison.Ordinal)) continue;
                    if (item.TryGetProperty("text", out JsonElement text) && text.ValueKind == JsonValueKind.String
                        && text.GetString() is { Length: > 0 } payload)
                    {
                        try
                        {
                            return JsonDocument.Parse(payload);
                        }
                        catch (JsonException)
                        {
                            throw new AiConnectionException($"Guidian returned unreadable {name} data.");
                        }
                    }
                }
            }
            return JsonDocument.Parse(result.GetRawText());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A session DELETE is best effort: 404/405/401 all mean the session is already gone.</summary>
    public async Task EndSessionAsync(CancellationToken cancellation)
    {
        if (_sessionId == null) return;
        string? session = _sessionId;
        _sessionId = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, _endpoint);
            AddHeaders(request);
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException) { }
        catch (TaskCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await EndSessionAsync(CancellationToken.None).ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task<JsonDocument?> RequestAsync(string method, object? parameters, bool notification,
        CancellationToken cancellation)
    {
        int id = notification ? 0 : ++_nextId;
        var payload = new Dictionary<string, object?> { ["jsonrpc"] = "2.0" };
        if (!notification) payload["id"] = id;
        payload["method"] = method;
        if (parameters != null) payload["params"] = parameters;

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        AddHeaders(request);
        if (_sessionId != null) request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);

        using HttpResponseMessage response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new GuidianSessionExpiredException();
        if ((int)response.StatusCode >= 400)
            throw new AiConnectionException($"Guidian MCP returned HTTP {(int)response.StatusCode}.",
                httpStatus: (int)response.StatusCode);

        if (response.Headers.TryGetValues("Mcp-Session-Id", out IEnumerable<string>? ids)
            && ids.FirstOrDefault() is { } session && IsHeaderSafe(session))
            _sessionId = session;

        if (notification) return null;

        string body = await ReadTextAsync(response.Content, cancellation).ConfigureAwait(false);
        bool events = string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream",
            StringComparison.OrdinalIgnoreCase);
        JsonDocument? document = FindResponse(body, events, id);
        if (document == null) throw new AiConnectionException("Guidian MCP did not answer the request.");

        if (document.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
        {
            string message = error.TryGetProperty("message", out JsonElement text) && text.ValueKind == JsonValueKind.String
                ? Sanitize(text.GetString())
                : "the request failed";
            document.Dispose();
            throw new AiConnectionException($"Guidian reported: {message}");
        }
        return document;
    }

    private void AddHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _accessToken);
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _protocolVersion);
    }

    /// <summary>Finds the JSON-RPC response for this request inside a JSON or SSE body.</summary>
    private static JsonDocument? FindResponse(string body, bool events, int id)
    {
        if (events)
        {
            string normalized = body.Replace("\r\n", "\n");
            foreach (string block in normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                var data = new StringBuilder();
                foreach (string line in block.Split('\n'))
                    if (line.StartsWith("data:", StringComparison.Ordinal))
                        data.Append(line[5..].TrimStart()).Append('\n');
                if (data.Length == 0) continue;
                if (TryReadResponse(data.ToString(), id) is { } found) return found;
            }
            return null;
        }
        return TryReadResponse(body, id);
    }

    private static JsonDocument? TryReadResponse(string json, int id)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("id", out JsonElement returned)
            && returned.ValueKind == JsonValueKind.Number && returned.TryGetInt32(out int returnedId)
            && returnedId == id) return document;
        document.Dispose();
        return null;
    }

    private static async Task<string> ReadTextAsync(HttpContent content, CancellationToken cancellation)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + count > MaximumBodyBytes)
                throw new AiConnectionException("The Guidian MCP response was too large.");
            memory.Write(buffer, 0, count);
        }
        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static string? FirstText(JsonElement result)
    {
        if (!result.TryGetProperty("content", out JsonElement content) || content.ValueKind != JsonValueKind.Array)
            return null;
        foreach (JsonElement item in content.EnumerateArray())
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("text", out JsonElement text)
                && text.ValueKind == JsonValueKind.String && text.GetString() is { Length: > 0 } value)
                return value;
        return null;
    }

    private static bool IsHeaderSafe(string value)
        => value.Length is > 0 and <= 512 && value.All(character => !char.IsControl(character));

    private static string Sanitize(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty
            : new string(value.Where(character => !char.IsControl(character)).Take(200).ToArray()).Trim();
}
