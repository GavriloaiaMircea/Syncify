namespace Syncify.Application.Spotify.Login;

public sealed class SpotifyConnectionService(
    ISpotifyConnectionStore connections,
    ISpotifyUserAccessToken accessToken,
    TimeProvider timeProvider)
{
    public static readonly TimeSpan ReconnectWarning = TimeSpan.FromDays(14);

    public async Task<SpotifyConnectionStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var connection = await connections.GetCurrentAsync(cancellationToken);

        return connection is null
            ? SpotifyConnectionStatus.NotConnected
            : new SpotifyConnectionStatus(
                Connected: true,
                connection.DisplayName,
                connection.AuthorizedAt,
                connection.RefreshTokenExpiresAt,
                connection.IsRefreshTokenExpiringWithin(ReconnectWarning, timeProvider));
    }

    /// <summary>Forgets the account: the stored connection and the access token in memory.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        accessToken.Clear();
        await connections.DeleteAsync(cancellationToken);
    }
}
