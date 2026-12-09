using Syncify.Application.Spotify;
using Syncify.Application.YouTube;
using Syncify.Domain.Playlists;

namespace Syncify.Application.Preview;

/// <summary>Matches every video of a YouTube playlist against Spotify without changing anything on either side.</summary>
public sealed class PlaylistPreviewService(IYouTubeClient youTube, VideoTrackSearch search)
{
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
        var found = new Dictionary<string, FoundVideo>(StringComparer.Ordinal);

        var retryAfter = await search.SearchAsync(
            toSearch,
            (result, _) =>
            {
                found[result.Video.VideoId] = result;
                return Task.CompletedTask;
            },
            cancellationToken);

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
