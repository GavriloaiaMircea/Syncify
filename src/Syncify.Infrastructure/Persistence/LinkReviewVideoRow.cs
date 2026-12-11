namespace Syncify.Infrastructure.Persistence;

/// <summary>
/// A video a link contains whose match awaits review, or was accepted by the owner and not yet synced by the link:
/// the link still needs that video's snapshot or track ID although it has not synced it.
/// </summary>
internal sealed class LinkReviewVideoRow
{
    public Guid LinkId { get; set; }

    public required string YouTubeVideoId { get; set; }

    /// <summary>The video's position in the YouTube playlist when the link last read it.</summary>
    public int Position { get; set; }
}
