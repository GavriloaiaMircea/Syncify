namespace Syncify.Domain.Sync;

/// <summary>
/// What the search found for one YouTube video, shared by every link that contains it. Only a matched video keeps
/// a Spotify track ID; nothing else about the Spotify side is stored (Spotify Developer Terms).
/// </summary>
public sealed record VideoMatch
{
    private VideoMatch(string videoId, VideoMatchStatus status, string? spotifyTrackId, DateTimeOffset matchedAt)
    {
        VideoId = videoId;
        Status = status;
        SpotifyTrackId = spotifyTrackId;
        MatchedAt = matchedAt;
    }

    public string VideoId { get; }

    public VideoMatchStatus Status { get; }

    /// <summary>Set only when <see cref="Status"/> is <see cref="VideoMatchStatus.Matched"/>.</summary>
    public string? SpotifyTrackId { get; }

    public DateTimeOffset MatchedAt { get; }

    public static VideoMatch Matched(string videoId, string spotifyTrackId, DateTimeOffset matchedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spotifyTrackId);
        return Restore(videoId, VideoMatchStatus.Matched, spotifyTrackId, matchedAt);
    }

    public static VideoMatch NeedsReview(string videoId, DateTimeOffset matchedAt) =>
        Restore(videoId, VideoMatchStatus.NeedsReview, null, matchedAt);

    public static VideoMatch NotFound(string videoId, DateTimeOffset matchedAt) =>
        Restore(videoId, VideoMatchStatus.NotFound, null, matchedAt);

    /// <summary>A match read back from storage.</summary>
    public static VideoMatch Restore(string videoId, VideoMatchStatus status, string? spotifyTrackId, DateTimeOffset matchedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoId);
        if ((status == VideoMatchStatus.Matched) != (spotifyTrackId is not null))
        {
            throw new ArgumentException("Exactly the matched videos have a Spotify track ID.", nameof(spotifyTrackId));
        }

        return new VideoMatch(videoId, status, spotifyTrackId, matchedAt.ToUniversalTime());
    }
}

public enum VideoMatchStatus
{
    Matched,

    /// <summary>The matcher found a likely track but was not sure enough; the owner decides.</summary>
    NeedsReview,

    NotFound,
}
