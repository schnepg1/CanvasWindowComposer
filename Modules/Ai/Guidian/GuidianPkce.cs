using System;
using System.Security.Cryptography;
using System.Text;

namespace CanvasDesktop.Ai.Guidian;

/// <summary>PKCE (RFC 7636) and OAuth state values for one sign-in attempt.</summary>
public static class GuidianPkce
{
    public const int SecretBytes = 32;

    /// <summary>A 32-byte random verifier is 43 base64url characters, inside the 43..128 requirement.</summary>
    public static string CreateVerifier() => Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));

    public static string CreateState() => Base64Url(RandomNumberGenerator.GetBytes(SecretBytes));

    /// <summary>BASE64URL(SHA256(ASCII(verifier))) without padding.</summary>
    public static string Challenge(string verifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(verifier);
        return Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    }

    internal static string Base64Url(byte[] value)
        => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
