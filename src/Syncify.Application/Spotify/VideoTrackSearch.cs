using Syncify.Application.YouTube;
using Syncify.Domain.Matching;

namespace Syncify.Application.Spotify;

/// <summary>Parses each video's title and searches Spotify for it, stopping at the first rate limit.</summary>
public sealed class VideoTrackSearch(SpotifyTrackFinder finder)
{
    // The Spotify client paces requests app-wide; two in flight only hide each other's latency.
    private const int MaxConcurrentSearches = 2;

    /// <summary>
    /// Searches the videos roughly in the order given and hands each result to <paramref name="onFound"/> as soon
    /// as it arrives. The callbacks never overlap, so they may use services that are not thread-safe, such as a
    /// DbContext. The caller picks the videos: unavailable ones and duplicates should be left out.
    /// </summary>
    /// <returns>How long Spotify asked to wait if it rate limited a search; null when every video was searched.</returns>
    public async Task<TimeSpan?> SearchAsync(
        IReadOnlyList<YouTubeVideo> videos,
        Func<FoundVideo, CancellationToken, Task> onFound,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(videos);
        ArgumentNullException.ThrowIfNull(onFound);

        using var oneCallbackAtATime = new SemaphoreSlim(1, 1);
        var retryAfterLock = new Lock();
        TimeSpan? retryAfter = null;

        using var stopSearching = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentSearches, CancellationToken = stopSearching.Token };

        try
        {
            await Parallel.ForEachAsync(videos, options, async (video, token) =>
            {
                var parsed = YouTubeTitleParser.Parse(video.Title, video.ChannelTitle);
                var search = await finder.FindAsync(parsed.ToTrack(video.Duration), token);

                if (!search.IsSuccess)
                {
                    // Both searches in flight can be rate limited; the first answer is the one reported.
                    lock (retryAfterLock)
                    {
                        retryAfter ??= search.RetryAfter;
                    }

                    // Every further request would be rate limited too, so stop and report instead.
                    await stopSearching.CancelAsync();
                    return;
                }

                // Not the loop's token: a search that finished before the rate limit is still handed over, so
                // nothing already paid for is lost.
                await oneCallbackAtATime.WaitAsync(cancellationToken);
                try
                {
                    await onFound(new FoundVideo(video, parsed, search), cancellationToken);
                }
                finally
                {
                    oneCallbackAtATime.Release();
                }
            });
        }
        catch (OperationCanceledException) when (retryAfter is not null && !cancellationToken.IsCancellationRequested)
        {
        }

        // Every search has finished by now, so retryAfter is read without the lock.
        return retryAfter;
    }
}
