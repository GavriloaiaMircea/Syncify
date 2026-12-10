using Syncify.Application.Spotify.Login;

namespace Syncify.Application.Sync;

/// <summary>"Sync now": queues a sync of a link for <see cref="SyncRunner"/>. The sync runs in the background.</summary>
public sealed class SyncNowService(
    IPlaylistSyncStore store,
    SpotifyStoredConnection storedConnection,
    SyncQueue queue,
    TimeProvider timeProvider)
{
    public async Task<SyncNowResult> RequestAsync(Guid linkId, CancellationToken cancellationToken)
    {
        var link = await store.GetLinkAsync(linkId, cancellationToken);
        if (link is null)
        {
            return SyncNowResult.LinkNotFound;
        }

        var (connection, _) = await storedConnection.ReadAsync(cancellationToken);
        if (connection is null)
        {
            return SyncNowResult.NotConnected;
        }

        if (!link.MayRunAt(timeProvider.GetUtcNow()))
        {
            return SyncNowResult.RetryLater(link.RetryNotBefore!.Value);
        }

        return queue.TryEnqueue(linkId) switch
        {
            SyncEnqueueResult.Queued => SyncNowResult.Queued,
            SyncEnqueueResult.AlreadyQueued => SyncNowResult.AlreadyQueued,
            SyncEnqueueResult.AlreadyRunning => SyncNowResult.AlreadyRunning,
            var other => throw new InvalidOperationException($"Unhandled enqueue result {other}."),
        };
    }
}
