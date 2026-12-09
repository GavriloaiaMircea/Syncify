using Syncify.Application.Spotify.Login;

namespace Syncify.Infrastructure.Spotify;

/// <summary>
/// Holds the connected user's access token in memory. A singleton shared by every request; the stored connection
/// keeps only the refresh token.
/// </summary>
internal sealed class SpotifyUserAccessToken : ISpotifyUserAccessToken
{
    private volatile UserToken? current;

    /// <summary>The token and its expiry, or null when there is none (no login since the app started, or disconnected).</summary>
    public (string Value, DateTimeOffset ExpiresAt)? Current => current is { } token ? (token.Value, token.ExpiresAt) : null;

    public void Set(string accessToken, DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        current = new UserToken(accessToken, expiresAt);
    }

    public void Clear() => current = null;

    private sealed record UserToken(string Value, DateTimeOffset ExpiresAt);
}
