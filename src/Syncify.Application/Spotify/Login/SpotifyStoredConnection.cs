using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Syncify.Domain.Spotify;

namespace Syncify.Application.Spotify.Login;

/// <summary>
/// Reads the stored connection for the use cases, and forgets it when it no longer works: the stored row and the
/// access token in memory, so status shows "not connected" and the owner simply logs in again.
/// </summary>
public sealed partial class SpotifyStoredConnection(
    ISpotifyConnectionStore connections,
    SpotifyUserAccessToken accessToken,
    ILogger<SpotifyStoredConnection> logger)
{
    /// <summary>
    /// The connected account, or null when none is connected. A stored refresh token that cannot be decrypted (e.g.
    /// the Data Protection keys were lost) is useless and would fail every request, so it is forgotten and reported
    /// with <c>WasUnreadable</c>.
    /// </summary>
    public async Task<(SpotifyConnection? Connection, bool WasUnreadable)> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await connections.GetCurrentAsync(cancellationToken), false);
        }
        catch (CryptographicException)
        {
            LogUnreadableRefreshToken(logger);
            await ForgetAsync(CancellationToken.None);
            return (null, true);
        }
    }

    /// <summary>Deletes the stored connection and the access token in memory.</summary>
    public async Task ForgetAsync(CancellationToken cancellationToken)
    {
        accessToken.Clear();
        await connections.DeleteAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The stored Spotify refresh token cannot be decrypted; the connection was deleted and the owner must log in again")]
    private static partial void LogUnreadableRefreshToken(ILogger logger);
}
