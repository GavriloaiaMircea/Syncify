using Syncify.Domain.Sync;

namespace Syncify.Application.Review;

/// <summary>A video awaiting the owner's review.</summary>
/// <param name="FoundAt">When the search stored the match.</param>
/// <param name="Playlists">The linked playlists that contain the video, oldest link first.</param>
public sealed record PendingReview(string VideoId, ReviewSnapshot Snapshot, DateTimeOffset FoundAt, IReadOnlyList<ReviewPlacement> Playlists)
{
    public Uri YouTubeVideoUrl => new($"https://www.youtube.com/watch?v={Uri.EscapeDataString(VideoId)}");
}
