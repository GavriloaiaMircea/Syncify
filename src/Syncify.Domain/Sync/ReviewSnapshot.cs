namespace Syncify.Domain.Sync;

/// <summary>
/// What the owner needs to decide on a video awaiting review: the video's YouTube title and channel (so the review
/// screen spends no YouTube quota) next to the best Spotify candidate.
/// </summary>
public sealed record ReviewSnapshot
{
    public ReviewSnapshot(string videoTitle, string? channelTitle, ReviewCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(videoTitle);
        ArgumentNullException.ThrowIfNull(candidate);

        VideoTitle = videoTitle;
        ChannelTitle = channelTitle;
        Candidate = candidate;
    }

    public string VideoTitle { get; }

    public string? ChannelTitle { get; }

    public ReviewCandidate Candidate { get; }
}
