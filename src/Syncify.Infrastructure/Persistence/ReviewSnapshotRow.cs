namespace Syncify.Infrastructure.Persistence;

/// <summary>
/// How a <see cref="Domain.Sync.ReviewSnapshot"/> is stored: one per video awaiting review, deleted when the owner
/// resolves it or no link has the video as a review video any more.
/// </summary>
internal sealed class ReviewSnapshotRow
{
    public required string YouTubeVideoId { get; set; }

    public required string VideoTitle { get; set; }

    public string? ChannelTitle { get; set; }

    public required string SpotifyTrackId { get; set; }

    public required string TrackName { get; set; }

    public required string[] ArtistNames { get; set; }

    public int DurationMs { get; set; }
}
