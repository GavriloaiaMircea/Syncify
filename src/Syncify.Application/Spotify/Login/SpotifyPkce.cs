using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Syncify.Application.Spotify.Login;

/// <summary>Proof Key for Code Exchange (RFC 7636, S256), and the login's <c>state</c>.</summary>
public static class SpotifyPkce
{
    /// <summary>A new code verifier: 64 base64url characters, within the 43–128 the RFC allows.</summary>
    public static string CreateCodeVerifier() => RandomBase64Url(48);

    /// <summary>A new unguessable <c>state</c> that ties the callback to a login this app started.</summary>
    public static string CreateState() => RandomBase64Url(32);

    /// <summary>The S256 code challenge: base64url(SHA-256(verifier)), without padding.</summary>
    public static string ChallengeFor(string codeVerifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(codeVerifier);
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
    }

    private static string RandomBase64Url(int byteCount) =>
        Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(byteCount));
}
