using Syncify.Application.Review;

namespace Syncify.Api.Endpoints;

/// <summary>
/// A video awaiting review: the YouTube side next to the Spotify candidate. The candidate links back to Spotify
/// (Spotify Developer Terms); the dashboard shows it with Spotify attribution.
/// </summary>
/// <param name="FoundAt">When the search found the candidate.</param>
/// <param name="Playlists">The linked playlists that contain the video, oldest link first.</param>
internal sealed record ReviewResponse(
    string VideoId,
    Uri YouTubeVideoUrl,
    string VideoTitle,
    string? ChannelTitle,
    IReadOnlyList<ReviewPlaylistResponse> Playlists,
    ReviewCandidateResponse Candidate,
    DateTimeOffset FoundAt)
{
    public static ReviewResponse From(PendingReview review)
    {
        var snapshot = review.Snapshot;
        var candidate = snapshot.Candidate;
        return new ReviewResponse(
            review.VideoId,
            review.YouTubeVideoUrl,
            snapshot.VideoTitle,
            snapshot.ChannelTitle,
            [.. review.Playlists.Select(playlist => new ReviewPlaylistResponse(
                playlist.LinkId, playlist.YouTubePlaylistId.Value, playlist.YouTubePlaylistId.Url, playlist.Position))],
            new ReviewCandidateResponse(
                candidate.SpotifyTrackUrl,
                candidate.TrackName,
                candidate.Artists,
                (long)candidate.Duration.TotalMilliseconds),
            review.FoundAt);
    }
}
