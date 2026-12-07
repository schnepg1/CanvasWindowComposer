using System;
using System.Collections.Generic;

namespace CanvasDesktop.Ai.Guidian;

/// <summary>
/// Endpoint configuration for the Guidian connection. The issuer is the only address the
/// desktop app talks to: authorization metadata, OAuth endpoints and MCP all live on it.
/// </summary>
public sealed class GuidianOptions
{
    /// <summary>The current Guidian development issuer. Release builds override it from config.ini.</summary>
    public const string DevelopmentIssuer =
        "https://f00a27a6-8faf-404c-94ae-f73d6848afb1-00-1yxweanxn0wrc.spock.replit.dev";

    public const string CallbackPath = "/oauth/callback";

    /// <summary>
    /// Redirect URI handed to the registration endpoint. The port is omitted so the authorization
    /// request may use whichever loopback port the listener received.
    /// </summary>
    public const string RegisteredRedirectUri = "http://127.0.0.1/oauth/callback";

    public const string ClientName = "Canvas Window Composer";

    public GuidianOptions(string? issuer = null) => Issuer = Normalize(issuer);

    public string Issuer { get; }

    public string McpUrl => Issuer + "/mcp";

    public string AuthorizationServerMetadataUrl => Issuer + "/.well-known/oauth-authorization-server";

    public IReadOnlyList<string> ProtectedResourceMetadataUrls =>
    [
        Issuer + "/.well-known/oauth-protected-resource",
        Issuer + "/.well-known/oauth-protected-resource/mcp"
    ];

    public static string Normalize(string? value) => TryNormalize(value, out string normalized) ? normalized : DevelopmentIssuer;

    /// <summary>Accepts only a bare https origin, because every Guidian endpoint is derived from it.</summary>
    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;
        if (uri.AbsolutePath is not ("/" or "")) return false;
        normalized = uri.GetLeftPart(UriPartial.Authority);
        return normalized.Length is > 0 and <= 2048;
    }

    public override string ToString() => Issuer;
}
