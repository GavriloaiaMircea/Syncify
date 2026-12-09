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

    /// <summary>Stores a new link. Throws when the YouTube playlist is linked already.</summary>
    Task AddLinkAsync(PlaylistLink link, CancellationToken cancellationToken);

    /// <summary>Adds the videos to the link's synced videos; ones stored already are left as they are.</summary>
    Task AddSyncedVideosAsync(Guid linkId, IReadOnlyCollection<string> videoIds, DateTimeOffset syncedAt, CancellationToken cancellationToken);

    Task SaveLastRunAsync(Guid linkId, SyncRunSummary summary, CancellationToken cancellationToken);

    /// <summary>The stored matches of those videos that have one.</summary>
    Task<IReadOnlyDictionary<string, VideoMatch>> GetMatchesAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken);

    /// <summary>Stores the match unless the video has one already (another link's run may have stored it first).</summary>
    Task AddMatchAsync(VideoMatch match, CancellationToken cancellationToken);

    /// <summary>Deletes every link, synced video and match, in one transaction.</summary>
    Task DeleteAllAsync(CancellationToken cancellationToken);
}
