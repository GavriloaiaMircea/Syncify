using System.Collections.Concurrent;
using Syncify.Application.Spotify;
using Syncify.Application.YouTube;
using Syncify.Domain.Matching;
using Syncify.Domain.Playlists;

namespace Syncify.Application.Preview;

/// <summary>Matches every video of a YouTube playlist against Spotify without changing anything on either side.</summary>
public sealed class PlaylistPreviewService(IYouTubeClient youTube, SpotifyTrackFinder finder)
{
    // The Spotify client paces requests app-wide; two in flight only hide each other's latency.
    private const int MaxConcurrentSearches = 2;

    public async Task<PlaylistPreviewResult> PreviewAsync(YouTubePlaylistId playlistId, CancellationToken cancellationToken)
    {
        var playlistResult = await youTube.GetPlaylistAsync(playlistId, cancellationToken);
        if (!playlistResult.IsSuccess)
        {
            return PlaylistPreviewResult.Failure(playlistResult.Error.Value);
        }

        var videos = playlistResult.Playlist.Videos;

        // A playlist can hold the same video more than once; each is searched once per run and the result reused.
        var toSearch = videos
            .Where(video => video.Availability == VideoAvailability.Available)
            .DistinctBy(video => video.VideoId, StringComparer.Ordinal)
            .ToList();
        var found = new ConcurrentDictionary<string, (ParsedTitle Parsed, TrackSearchResult Search)>(StringComparer.Ordinal);

        var retryAfterLock = new Lock();
        TimeSpan? retryAfter = null;

        using var stopSearching = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentSearches, CancellationToken = stopSearching.Token };

        try
        {
            await Parallel.ForEachAsync(toSearch, options, async (video, token) =>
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

                found[video.VideoId] = (parsed, search);
            });
        }
        catch (OperationCanceledException) when (retryAfter is not null && !cancellationToken.IsCancellationRequested)
        {
        }

        // Every search has finished by now, so retryAfter is read without the lock.
        if (retryAfter is { } wait)
        {
            return PlaylistPreviewResult.SpotifyRateLimited(wait);
        }

        var tracks = videos
            .Select(video => found.TryGetValue(video.VideoId, out var result)
                ? new TrackPreview(video, result.Parsed, result.Search)
                : new TrackPreview(video, null, null))
            .ToList();

        return PlaylistPreviewResult.Success(new PlaylistPreview(playlistResult.Playlist, tracks));
    }
}
