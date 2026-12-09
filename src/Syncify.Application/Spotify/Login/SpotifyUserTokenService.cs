using Microsoft.Extensions.Logging;

namespace Syncify.Application.Spotify.Login;

/// <summary>
/// Hands out the connected user's access token, refreshing it from the stored refresh token when it is missing or
/// about to expire. Scoped, because it uses the connection store; the token and the refresh lock live in the
/// <see cref="SpotifyUserAccessToken"/> singleton.
/// </summary>
public sealed partial class SpotifyUserTokenService(
    SpotifyStoredConnection storedConnection,
    ISpotifyConnectionStore connections,
    ISpotifyLoginClient spotify,
    SpotifyUserAccessToken accessToken,
    ILogger<SpotifyUserTokenService> logger)
{
    public Task<SpotifyAccessTokenResult> GetAccessTokenAsync(CancellationToken cancellationToken) =>
        accessToken.GetOrRefreshAsync(RefreshAsync, cancellationToken);

    /// <summary>Forgets a token Spotify answered 401 to, so the next <see cref="GetAccessTokenAsync"/> refreshes.</summary>
    public void Invalidate(string rejectedAccessToken) => accessToken.Invalidate(rejectedAccessToken);

    private async Task<SpotifyAccessTokenResult> RefreshAsync(CancellationToken cancellationToken)
    {
        var (connection, wasUnreadable) = await storedConnection.ReadAsync(cancellationToken);
        if (wasUnreadable)
        {
            return SpotifyAccessTokenResult.ReconnectRequired;
        }

        if (connection is null)
        {
            return SpotifyAccessTokenResult.NotConnected;
        }

        // From here on the request token is not used: once Spotify rotates the refresh token the old one stops
        // working, so a caller that gives up must not stop the new one from being saved.
        var refresh = await spotify.RefreshAccessTokenAsync(connection.RefreshToken, CancellationToken.None);
        if (refresh.RefreshTokenRejected)
        {
            LogRefreshTokenRejected(logger);
            await storedConnection.ForgetAsync(CancellationToken.None);
            return SpotifyAccessTokenResult.ReconnectRequired;
        }

        if (!refresh.IsSuccess)
        {
            return SpotifyAccessTokenResult.RateLimited(refresh.RetryAfter!.Value);
        }

        var tokens = refresh.Tokens;
        if (tokens.RefreshToken is { } rotated && rotated != connection.RefreshToken)
        {
            connection.ReplaceRefreshToken(rotated);
            await connections.SaveAsync(connection, CancellationToken.None);
        }

        accessToken.Set(tokens.AccessToken, tokens.AccessTokenExpiresAt);
        return SpotifyAccessTokenResult.Success(tokens.AccessToken);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Spotify refused the stored refresh token (expired or revoked); the connection was deleted and the owner must log in again")]
    private static partial void LogRefreshTokenRejected(ILogger logger);
}
