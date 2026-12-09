namespace Syncify.Application.Spotify.Login;

public sealed class SpotifyConnectionService(SpotifyStoredConnection storedConnection, TimeProvider timeProvider)
{
    public static readonly TimeSpan ReconnectWarning = TimeSpan.FromDays(14);

    public async Task<SpotifyConnectionStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var (connection, _) = await storedConnection.ReadAsync(cancellationToken);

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
    public Task DisconnectAsync(CancellationToken cancellationToken) => storedConnection.ForgetAsync(cancellationToken);
}
