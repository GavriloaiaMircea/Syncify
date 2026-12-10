namespace Syncify.Application.Sync;

/// <summary>
/// Unlinks a YouTube playlist: drops its queued sync, stops a running one, and deletes the link with the Spotify data
/// no other link uses. The Spotify playlist itself stays in the owner's account.
/// </summary>
public sealed class PlaylistUnlinkService(IPlaylistSyncStore store, SyncQueue queue, SyncLeases leases)
{
    /// <summary>False when there is no such link.</summary>
    public async Task<bool> UnlinkAsync(Guid linkId, CancellationToken cancellationToken)
    {
        queue.Remove(linkId);

        // Holding the lease keeps a sync of this link from starting until the delete is done; one started later finds
        // no link.
        using var lease = await leases.TakeOverAsync(SyncLeases.SyncKey(linkId), cancellationToken);
        if (lease is null)
        {
            // A disconnect is deleting every link, this one included.
            return true;
        }

        return await store.DeleteLinkAsync(linkId, CancellationToken.None);
    }
}
