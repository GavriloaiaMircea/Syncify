using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Syncify.Domain.Spotify;

namespace Syncify.Application.Spotify.Login;

/// <summary>
/// Hands out the connected user's access token, refreshing it from the stored refresh token when it is missing or
/// about to expire. Scoped, because it uses the connection store; the token and the refresh lock live in the
/// <see cref="SpotifyUserAccessToken"/> singleton.
/// </summary>
public sealed partial class SpotifyUserTokenService(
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
        SpotifyConnection? connection;
        try
        {
            connection = await connections.GetCurrentAsync(cancellationToken);
        }
        catch (CryptographicException)
        {
            // E.g. the Data Protection keys were lost. The token is useless, and keeping it would fail every request.
            LogUnreadableRefreshToken(logger);
            return await ForgetConnectionAsync();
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
            return await ForgetConnectionAsync();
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

    private async Task<SpotifyAccessTokenResult> ForgetConnectionAsync()
    {
        accessToken.Clear();
        await connections.DeleteAsync(CancellationToken.None);
        return SpotifyAccessTokenResult.ReconnectRequired;
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Spotify refused the stored refresh token (expired or revoked); the connection was deleted and the owner must log in again")]
    private static partial void LogRefreshTokenRejected(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The stored Spotify refresh token cannot be decrypted; the connection was deleted and the owner must log in again")]
    private static partial void LogUnreadableRefreshToken(ILogger logger);
}
