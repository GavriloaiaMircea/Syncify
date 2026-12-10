using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Application.Sync;

/// <summary>
/// Playlist links, what each has synced, and the stored match of each YouTube video. Holds only IDs, statuses and
/// timestamps: no Spotify names, artists or search results.
/// </summary>
public interface IPlaylistSyncStore
{
    Task<PlaylistLink?> GetLinkAsync(Guid linkId, CancellationToken cancellationToken);

    Task<PlaylistLink?> FindLinkAsync(YouTubePlaylistId youTubePlaylistId, CancellationToken cancellationToken);

    /// <summary>Every link, oldest first.</summary>
    Task<IReadOnlyList<PlaylistLink>> ListLinksAsync(CancellationToken cancellationToken);

    /// <summary>Stores a new link. Throws when the YouTube playlist is linked already.</summary>
    Task AddLinkAsync(PlaylistLink link, CancellationToken cancellationToken);

    /// <summary>Adds the videos to the link's synced videos; ones stored already are left as they are.</summary>
    Task AddSyncedVideosAsync(Guid linkId, IReadOnlyCollection<string> videoIds, DateTimeOffset syncedAt, CancellationToken cancellationToken);

    Task SaveLastRunAsync(Guid linkId, SyncRunSummary summary, CancellationToken cancellationToken);

    /// <summary>Sets or clears (null) the time before which the link is not synced again.</summary>
    Task SaveRetryNotBeforeAsync(Guid linkId, DateTimeOffset? retryNotBefore, CancellationToken cancellationToken);

    /// <summary>The stored matches of those videos that have one.</summary>
    Task<IReadOnlyDictionary<string, VideoMatch>> GetMatchesAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken);

    /// <summary>Stores the match unless the video has one already (another link's run may have stored it first).</summary>
    Task AddMatchAsync(VideoMatch match, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the link and its synced videos, then every match with a Spotify track ID whose video no remaining link
    /// has synced (Spotify Developer Terms: Spotify data is kept only while a link uses it), in one transaction.
    /// Matches without a track ID hold no Spotify data and stay. False when there is no such link.
    /// </summary>
    Task<bool> DeleteLinkAsync(Guid linkId, CancellationToken cancellationToken);

    /// <summary>Deletes every link, synced video and match, in one transaction.</summary>
    Task DeleteAllAsync(CancellationToken cancellationToken);
}
