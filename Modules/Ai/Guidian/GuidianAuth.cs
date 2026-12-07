using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Ai.Guidian;

/// <summary>
/// One authorization-code + PKCE sign-in against Guidian. The loopback listener is bound before the
/// browser opens, the client is registered for that listener's port-bearing redirect URI (Guidian
/// rejects a loopback redirect without a port), and the verifier/state pair is discarded afterwards.
/// </summary>
public sealed class GuidianAuth(HttpClient http, IGuidianCredentialStore store, Action<Uri> openBrowser)
{
    private const int MaximumTokenSeconds = 31 * 24 * 60 * 60;
    private GuidianClientRegistration? _registration;

    public async Task<GuidianCredential> AuthorizeAsync(
        GuidianOptions options, GuidianMetadata metadata, string? knownClientId, string? knownRedirectUri,
        CancellationToken cancellation)
    {
        string verifier = GuidianPkce.CreateVerifier();
        string state = GuidianPkce.CreateState();
        string challenge = GuidianPkce.Challenge(verifier);
        GuidianClientRegistration? registration = null;
        Uri? redirect = null;

        var listener = new LoopbackOAuthBrowser(openBrowser, GuidianOptions.CallbackPath);
        Uri callback = await listener.AuthorizeAsync(async uri =>
        {
            if (uri.Scheme != Uri.UriSchemeHttp || uri.Host != "127.0.0.1"
                || uri.AbsolutePath != GuidianOptions.CallbackPath)
                throw new AiConnectionException("The Guidian sign-in callback is not a supported loopback address.");
            redirect = uri;
            // Guidian only accepts a loopback redirect that names its port, so registration runs after
            // the bind, with the exact URI the listener will answer on, and before the browser opens.
            string redirectUri = uri.GetLeftPart(UriPartial.Path);
            if (!GuidianOptions.IsSupportedRedirectUri(redirectUri))
                throw new AiConnectionException("The Guidian sign-in callback is not a loopback address with a port.");
            registration = await EnsureRegistrationAsync(metadata, knownClientId, knownRedirectUri, redirectUri, cancellation)
                .ConfigureAwait(false);
            return BuildAuthorizeUrl(metadata, registration, uri, state, challenge);
        }, cancellation).ConfigureAwait(false);

        if (redirect == null || !string.Equals(callback.GetLeftPart(UriPartial.Path),
                redirect.GetLeftPart(UriPartial.Path), StringComparison.Ordinal))
            throw new AiConnectionException("The Guidian sign-in callback could not be verified.");

        Dictionary<string, string> query = ChatGptOAuth.ParseQuery(callback.Query);
        if (!query.TryGetValue("state", out string? returnedState) || !FixedEquals(state, returnedState))
            throw new AiConnectionException("The Guidian sign-in state did not match. Start sign-in again.");
        if (query.ContainsKey("error"))
            throw new AiConnectionException(DescribeError(query));
        if (!query.TryGetValue("code", out string? code) || string.IsNullOrWhiteSpace(code) || code.Length > 8192)
            throw new AiConnectionException("Guidian returned no authorization code. Try again.");

        using JsonDocument exchanged = await PostFormAsync(metadata.TokenEndpoint, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirect.AbsoluteUri,
            ["client_id"] = registration!.ClientId,
            ["code_verifier"] = verifier
        }, cancellation).ConfigureAwait(false);

        GuidianCredential credential = ReadCredential(options, registration!.ClientId,
            registration.RedirectUri, exchanged.RootElement);
        store.Save(credential);
        return credential;
    }

    /// <summary>Revokes the access token; Guidian ignores the hint and the client id.</summary>
    public async Task<bool> RevokeAsync(GuidianMetadata metadata, GuidianCredential credential, CancellationToken cancellation)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, metadata.RevocationEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = credential.AccessToken })
            };
            using HttpResponseMessage response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private async Task<GuidianClientRegistration> EnsureRegistrationAsync(GuidianMetadata metadata,
        string? knownClientId, string? knownRedirectUri, string redirectUri, CancellationToken cancellation)
    {
        if (_registration is { } cached && cached.RedirectUri == redirectUri) return cached;
        // A registration names one redirect URI, so a client id from an earlier port cannot be reused.
        if (GuidianRegistration.IsSafeId(knownClientId)
            && string.Equals(knownRedirectUri, redirectUri, StringComparison.Ordinal))
            return _registration = new GuidianClientRegistration(knownClientId!, redirectUri);
        return _registration = await GuidianRegistration
            .RegisterAsync(http, metadata, GuidianOptions.ClientName, redirectUri, cancellation).ConfigureAwait(false);
    }

    private static Uri BuildAuthorizeUrl(GuidianMetadata metadata, GuidianClientRegistration registration,
        Uri redirect, string state, string challenge)
    {
        var parameters = new Dictionary<string, string>
        {
            ["client_id"] = registration.ClientId,
            ["redirect_uri"] = redirect.AbsoluteUri,
            ["response_type"] = "code",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state
        };
        return new Uri(metadata.AuthorizationEndpoint.AbsoluteUri + "?" + string.Join("&",
            parameters.Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value))));
    }

    private static GuidianCredential ReadCredential(GuidianOptions options, string clientId, string redirectUri,
        JsonElement root)
    {
        string? access = ReadString(root, "access_token");
        string? type = ReadString(root, "token_type");
        int seconds = root.TryGetProperty("expires_in", out JsonElement expires) && expires.ValueKind == JsonValueKind.Number
            && expires.TryGetInt32(out int parsed) ? parsed : 0;
        string[] scopes = ReadString(root, "scope") is { Length: > 0 } scope
            ? scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(32).ToArray()
            : [];

        if (string.IsNullOrWhiteSpace(access) || access.Length > 65536 || access.Any(char.IsControl)
            || !string.Equals(type, "Bearer", StringComparison.OrdinalIgnoreCase)
            || seconds is <= 0 or > MaximumTokenSeconds)
            throw new AiConnectionException("Guidian returned invalid credentials. Reconnect Guidian.");

        return new GuidianCredential(options.Issuer, clientId, redirectUri, null,
            access, DateTimeOffset.UtcNow.AddSeconds(seconds), scopes);
    }

    private async Task<JsonDocument> PostFormAsync(Uri endpoint, Dictionary<string, string> fields, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(fields) };
        using HttpResponseMessage response = await http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string? detail = null;
            try
            {
                using JsonDocument error = await BoundedHttp.ReadJsonAsync(response, cancellation).ConfigureAwait(false);
                detail = ReadString(error.RootElement, "error_description") ?? ReadString(error.RootElement, "error");
            }
            catch (JsonException) { }
            if ((int)response.StatusCode == 400 && detail == "invalid_grant")
                throw new AiConnectionException(
                    "The Guidian authorization code expired or was already used. Start sign-in again.",
                    httpStatus: 400, serviceCode: detail);
            string suffix = Sanitize(detail) is { Length: > 0 } clean ? " " + clean : "";
            throw new AiConnectionException($"Guidian authorization returned HTTP {(int)response.StatusCode}.{suffix}",
                httpStatus: (int)response.StatusCode, serviceCode: detail);
        }
        return await BoundedHttp.ReadJsonAsync(response, cancellation).ConfigureAwait(false);
    }

    private static string? ReadString(JsonElement root, string property)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out JsonElement value)
            && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string DescribeError(Dictionary<string, string> query)
    {
        string? code = query.GetValueOrDefault("error");
        string? detail = Sanitize(query.GetValueOrDefault("error_description"));
        if (code == "access_denied") return "Guidian sign-in was declined. You can try again.";
        return "Guidian sign-in could not complete" + (detail is { Length: > 0 } text ? ": " + text : ".") + " Try again.";
    }

    /// <summary>Server text is data: cap it and drop control characters before it reaches the UI.</summary>
    private static string? Sanitize(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? null
            : new string(value.Where(character => !char.IsControl(character)).Take(200).ToArray()).Trim();

    private static bool FixedEquals(string expected, string? actual)
        => actual != null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(expected), System.Text.Encoding.UTF8.GetBytes(actual));
}
