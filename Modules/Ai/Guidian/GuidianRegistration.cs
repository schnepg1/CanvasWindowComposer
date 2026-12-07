using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Ai.Guidian;

/// <summary>A public desktop client Guidian registered for this install.</summary>
public sealed record GuidianClientRegistration(string ClientId, string RedirectUri)
{
    public override string ToString() => "Guidian client registration";
}

/// <summary>Registers the desktop app without a secret, using the listener's port-bearing loopback redirect.</summary>
public static class GuidianRegistration
{
    public static async Task<GuidianClientRegistration> RegisterAsync(
        HttpClient http, GuidianMetadata metadata, string clientName, string redirectUri, CancellationToken cancellation)
    {
        if (!GuidianOptions.IsSupportedRedirectUri(redirectUri))
            throw new AiConnectionException("The Guidian sign-in callback needs an explicit loopback port.");

        var payload = new Dictionary<string, object?>
        {
            ["client_name"] = clientName,
            ["redirect_uris"] = new[] { redirectUri }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, metadata.RegistrationEndpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        using HttpResponseMessage response = await http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new AiConnectionException($"Guidian client registration returned HTTP {(int)response.StatusCode}.",
                httpStatus: (int)response.StatusCode);

        using JsonDocument document = await BoundedHttp.ReadJsonAsync(response, cancellation).ConfigureAwait(false);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new AiConnectionException("Guidian client registration was not a JSON object.");

        if (root.TryGetProperty("client_secret", out JsonElement secret) && secret.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(secret.GetString()))
            throw new AiConnectionException("Guidian returned a client secret, which a desktop client must not store.");

        string? clientId = root.TryGetProperty("client_id", out JsonElement id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;
        if (!IsSafeId(clientId))
            throw new AiConnectionException("Guidian client registration returned no usable client id.");

        return new GuidianClientRegistration(clientId!, redirectUri);
    }

    /// <summary>Client ids are opaque; reject control characters and oversized values before they reach a URL.</summary>
    internal static bool IsSafeId(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Length <= 512
            && value.All(character => !char.IsControl(character) && character is not ('&' or '=' or '#' or '?' or ' '));
}
