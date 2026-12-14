using Syncify.Application.Review;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Application.Sync;

/// <summary>
/// Playlist links, what each has synced, and the stored match of each YouTube video. Holds only IDs, statuses and
/// timestamps, except for a video awaiting review, whose <see cref="ReviewSnapshot"/> (the candidate's name, artists
/// and duration) is kept until the owner resolves it or no link has it as a review video any more.
/// </summary>
/// <remarks>
/// A link's review videos are the videos it contains whose match awaits review, or was accepted by the owner and not
/// yet synced by that link. They are what tells an unlink which snapshots and accepted track IDs are still needed.
/// </remarks>
public interface IPlaylistSyncStore
{
    Task<PlaylistLink?> GetLinkAsync(Guid linkId, CancellationToken cancellationToken);

    Task<PlaylistLink?> FindLinkAsync(YouTubePlaylistId youTubePlaylistId, CancellationToken cancellationToken);

    /// <summary>Every link, oldest first.</summary>
    Task<IReadOnlyList<PlaylistLink>> ListLinksAsync(CancellationToken cancellationToken);

    /// <summary>Stores a new link. Throws when the YouTube playlist is linked already.</summary>
    Task AddLinkAsync(PlaylistLink link, CancellationToken cancellationToken);

    /// <summary>
    /// Adds the videos to the link's synced videos; ones stored already are left as they are. They stop being review
    /// videos of the link.
    /// </summary>
    Task AddSyncedVideosAsync(Guid linkId, IReadOnlyCollection<string> videoIds, DateTimeOffset syncedAt, CancellationToken cancellationToken);

    Task SaveLastRunAsync(Guid linkId, SyncRunSummary summary, CancellationToken cancellationToken);

    /// <summary>Sets or clears (null) the time before which the link is not synced again.</summary>
    Task SaveRetryNotBeforeAsync(Guid linkId, DateTimeOffset? retryNotBefore, CancellationToken cancellationToken);

    /// <summary>The stored matches of those videos that have one, those awaiting review with their snapshot.</summary>
    Task<IReadOnlyDictionary<string, VideoMatch>> GetMatchesAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the match unless the video has one already (another link's run may have stored it first), except that a
    /// stored match that <see cref="VideoMatch.IsSearchedAgain"/> is replaced. A match awaiting review is stored with its
    /// snapshot, and as a review video of the link in <paramref name="foundIn"/>, in one transaction.
    /// </summary>
    Task AddMatchAsync(VideoMatch match, LinkPosition foundIn, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces the link's review videos with those of <paramref name="positions"/> whose stored match awaits review,
    /// or was accepted by the owner and not yet synced by this link; the others (e.g. rejected meanwhile) are left out.
    /// Then deletes every review snapshot that no link has as a review video. One transaction.
    /// </summary>
    /// <param name="positions">Video IDs the link contains, each with its position in the YouTube playlist.</param>
    Task SaveReviewVideosAsync(Guid linkId, IReadOnlyDictionary<string, int> positions, CancellationToken cancellationToken);

    /// <summary>
    /// Every video awaiting review, with its snapshot and the links that have it as a review video (oldest link first),
    /// ordered by its oldest such link, then its position there, then when it was found.
    /// </summary>
    Task<IReadOnlyList<PendingReview>> ListReviewsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// If the video still awaits review, stores the owner's decision (<paramref name="resolved"/>, from
    /// <see cref="VideoMatch.TryResolve"/>) and deletes the snapshot in one transaction; a rejected video also stops
    /// being a review video of every link. False, with nothing changed, when it no longer awaits review.
    /// </summary>
    Task<bool> ResolveReviewAsync(VideoMatch resolved, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes the link with its synced and review videos, then the Spotify data no remaining link uses (Spotify
    /// Developer Terms), in one transaction: every match with a Spotify track ID whose video no remaining link has
    /// synced or has as a review video, and every review snapshot no remaining link has as a review video. Matches
    /// without a track ID stay, so those videos are not searched again. False when there is no such link.
    /// </summary>
    Task<bool> DeleteLinkAsync(Guid linkId, CancellationToken cancellationToken);

    /// <summary>Deletes every link, synced video, review video, match and review snapshot, in one transaction.</summary>
    Task DeleteAllAsync(CancellationToken cancellationToken);
}
