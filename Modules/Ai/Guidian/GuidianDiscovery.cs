using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop.Ai.Guidian;

/// <summary>Everything the connection needs, taken from Guidian's own metadata.</summary>
public sealed record GuidianMetadata(
    string Issuer,
    Uri AuthorizationEndpoint,
    Uri TokenEndpoint,
    Uri RevocationEndpoint,
    Uri RegistrationEndpoint,
    string Resource,
    string[] Scopes)
{
    public override string ToString() => Issuer;
}

/// <summary>Reads authorization-server and protected-resource metadata and rejects anything unexpected.</summary>
public static class GuidianDiscovery
{
    internal const string RequiredChallengeMethod = "S256";
    internal const string PublicClientAuthMethod = "none";
    internal const string BearerHeaderMethod = "header";

    public static async Task<GuidianMetadata> DiscoverAsync(HttpClient http, GuidianOptions options, CancellationToken cancellation)
    {
        using JsonDocument document = await BoundedHttp
            .GetJsonAsync(http, new Uri(options.AuthorizationServerMetadataUrl), cancellation).ConfigureAwait(false);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new AiConnectionException("Guidian authorization metadata was not a JSON object.");

        if (!string.Equals(ReadString(root, "issuer"), options.Issuer, StringComparison.Ordinal))
            throw new AiConnectionException("Guidian authorization metadata did not match the configured issuer.");

        if (!ContainsString(root, "code_challenge_methods_supported", RequiredChallengeMethod))
            throw new AiConnectionException("Guidian does not offer PKCE S256, so the connection was refused.");

        if (root.TryGetProperty("token_endpoint_auth_methods_supported", out JsonElement methods)
            && methods.ValueKind == JsonValueKind.Array
            && !methods.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String
                && string.Equals(item.GetString(), PublicClientAuthMethod, StringComparison.Ordinal)))
            throw new AiConnectionException("Guidian does not accept a public desktop client without a secret.");

        string resource = await ReadResourceAsync(http, options, cancellation).ConfigureAwait(false);

        return new GuidianMetadata(
            options.Issuer,
            TrustedEndpoint(root, options, "authorization_endpoint"),
            TrustedEndpoint(root, options, "token_endpoint"),
            TrustedEndpoint(root, options, "revocation_endpoint"),
            TrustedEndpoint(root, options, "registration_endpoint"),
            resource,
            ReadStrings(root, "scopes_supported"));
    }

    /// <summary>Protected-resource metadata lives at the root and at the MCP path; either is accepted.</summary>
    private static async Task<string> ReadResourceAsync(HttpClient http, GuidianOptions options, CancellationToken cancellation)
    {
        AiConnectionException? failure = null;
        foreach (string url in options.ProtectedResourceMetadataUrls)
        {
            try
            {
                using JsonDocument document = await BoundedHttp.GetJsonAsync(http, new Uri(url), cancellation).ConfigureAwait(false);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new AiConnectionException("Guidian protected resource metadata was not a JSON object.");

                string? resource = ReadString(root, "resource");
                if (!string.Equals(resource, options.McpUrl, StringComparison.Ordinal))
                    throw new AiConnectionException("Guidian protected resource metadata did not describe its MCP endpoint.");

                if (root.TryGetProperty("authorization_servers", out JsonElement servers)
                    && servers.ValueKind == JsonValueKind.Array
                    && !servers.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String
                        && string.Equals(item.GetString(), options.Issuer, StringComparison.Ordinal)))
                    throw new AiConnectionException("Guidian protected resource metadata named an unexpected authorization server.");

                if (root.TryGetProperty("bearer_methods_supported", out JsonElement bearer)
                    && bearer.ValueKind == JsonValueKind.Array
                    && !bearer.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String
                        && string.Equals(item.GetString(), BearerHeaderMethod, StringComparison.OrdinalIgnoreCase)))
                    throw new AiConnectionException("Guidian did not advertise bearer tokens in the authorization header.");

                return resource!;
            }
            catch (AiConnectionException ex)
            {
                failure = ex;
            }
        }
        throw failure ?? new AiConnectionException("Guidian protected resource metadata is unavailable.");
    }

    /// <summary>Every endpoint must stay on the configured https issuer; nothing is trusted from the payload itself.</summary>
    private static Uri TrustedEndpoint(JsonElement root, GuidianOptions options, string property)
    {
        string? value = ReadString(root, property);
        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0
            || !string.Equals(uri.Host, new Uri(options.Issuer).Host, StringComparison.OrdinalIgnoreCase))
            throw new AiConnectionException($"Guidian did not advertise a usable {property.Replace('_', ' ')}.");
        return uri;
    }

    private static string? ReadString(JsonElement root, string property)
        => root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool ContainsString(JsonElement root, string property, string expected)
        => root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            && value.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String
                && string.Equals(item.GetString(), expected, StringComparison.Ordinal));

    private static string[] ReadStrings(JsonElement root, string property)
        => root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString() ?? string.Empty)
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Take(32)
                .ToArray()
            : [];
}
