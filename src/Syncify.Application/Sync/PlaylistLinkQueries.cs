namespace Syncify.Application.Sync;

/// <summary>Reads the links for the API: the stored link and last run, with the in-memory state of its sync job.</summary>
public sealed class PlaylistLinkQueries(IPlaylistSyncStore store, SyncQueue queue)
{
    public async Task<IReadOnlyList<PlaylistLinkView>> ListAsync(CancellationToken cancellationToken)
    {
        var links = await store.ListLinksAsync(cancellationToken);
        return [.. links.Select(link => new PlaylistLinkView(link, queue.GetState(link.Id)))];
    }

    public async Task<PlaylistLinkView?> GetAsync(Guid linkId, CancellationToken cancellationToken) =>
        await store.GetLinkAsync(linkId, cancellationToken) is { } link
            ? new PlaylistLinkView(link, queue.GetState(link.Id))
            : null;
}
