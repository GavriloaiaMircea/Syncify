using Syncify.Application.Sync;

namespace Syncify.Application.Spotify.Login;

public sealed class SpotifyConnectionService(
    SpotifyStoredConnection storedConnection,
    IPlaylistSyncStore syncStore,
    SyncLeases syncLeases,
    SyncQueue syncQueue,
    TimeProvider timeProvider)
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

    /// <summary>
    /// Forgets the account: the stored connection, the access token in memory, and every link, synced video and
    /// match (Spotify Developer Terms: the user's Spotify data goes when they disconnect). Queued syncs are dropped and
    /// running ones stopped first, so none writes anything after the delete. Only an explicit disconnect does this: a
    /// login that merely stopped working keeps the sync data for when the owner logs in again.
    /// </summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        using (await syncLeases.BlockAsync(cancellationToken))
        {
            // Inside the block, so a queued job the runner starts meanwhile is refused its lease. One queued by a
            // request that read its link before the delete finds no link when it runs.
            syncQueue.Clear();
            await syncStore.DeleteAllAsync(cancellationToken);
            await storedConnection.ForgetAsync(cancellationToken);
        }
    }
}
