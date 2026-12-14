using Syncify.Application.Sync;
using Syncify.Domain.Sync;

namespace Syncify.Application.Review;

/// <summary>
/// Lets the owner resolve the videos the matcher was not sure about. Resolving calls nothing on Spotify: an accepted
/// track is added by the next sync of each link that contains the video.
/// </summary>
public sealed class ReviewService(IPlaylistSyncStore store, TimeProvider timeProvider)
{
    /// <summary>Every video awaiting review, ordered by linked playlist (oldest link first) and position in it.</summary>
    public Task<IReadOnlyList<PendingReview>> ListAsync(CancellationToken cancellationToken) =>
        store.ListReviewsAsync(cancellationToken);

    /// <summary>False when the video is not awaiting review: unknown, never ambiguous, or resolved already.</summary>
    public async Task<bool> ResolveAsync(string videoId, ReviewAnswer answer, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoId);

        var stored = await store.GetMatchesAsync([videoId], cancellationToken);
        if (!stored.TryGetValue(videoId, out var match) || !match.TryResolve(answer, timeProvider.GetUtcNow(), out var resolved))
        {
            return false;
        }

        // The store checks again inside its transaction: a second answer that raced this one is refused there.
        return await store.ResolveReviewAsync(resolved, cancellationToken);
    }
}
