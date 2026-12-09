namespace Syncify.Infrastructure.Persistence;

/// <summary>A video whose track a link added to its Spotify playlist, or found already there.</summary>
internal sealed class PlaylistLinkVideoRow
{
    public Guid LinkId { get; set; }

    public required string YouTubeVideoId { get; set; }

    public DateTimeOffset SyncedAt { get; set; }
}
