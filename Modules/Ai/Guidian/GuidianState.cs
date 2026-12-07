using System;

namespace CanvasDesktop.Ai.Guidian;

/// <summary>
/// One Guidian connection. Subject is the account id Guidian returned from <c>get_my_account</c>;
/// it stays empty until the first authenticated tool call.
/// </summary>
public sealed record GuidianCredential(
    string Issuer,
    string ClientId,
    string RedirectUri,
    string? Subject,
    string AccessToken,
    DateTimeOffset ExpiresAt,
    string[] Scopes)
{
    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAt - TimeSpan.FromMinutes(1);

    public override string ToString() => "Guidian credentials (redacted)";
}

/// <summary>The host supplies encrypted, atomic, user-scoped storage for this credential.</summary>
public interface IGuidianCredentialStore
{
    GuidianCredential? Load();
    void Save(GuidianCredential credential);
    void Clear();
}

/// <summary>Guidian issued no refresh token, so an expired or rejected token needs a new sign-in.</summary>
public sealed class GuidianSessionExpiredException()
    : AiConnectionException("Your Guidian session expired. Reconnect Guidian to continue.");
