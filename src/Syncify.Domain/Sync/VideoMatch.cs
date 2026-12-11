using System.Diagnostics.CodeAnalysis;

namespace Syncify.Domain.Sync;

/// <summary>
/// What the search found for one YouTube video, shared by every link that contains it. A matched video keeps a
/// Spotify track ID; a video awaiting review keeps a <see cref="ReviewSnapshot"/> of the candidate until the owner
/// decides. Nothing else about the Spotify side is stored (Spotify Developer Terms).
/// </summary>
public sealed record VideoMatch
{
    private VideoMatch(
        string videoId,
        VideoMatchStatus status,
        string? spotifyTrackId,
        DateTimeOffset matchedAt,
        bool resolvedByOwner,
        ReviewSnapshot? review)
    {
        VideoId = videoId;
        Status = status;
        SpotifyTrackId = spotifyTrackId;
        MatchedAt = matchedAt;
        ResolvedByOwner = resolvedByOwner;
        Review = review;
    }

    public string VideoId { get; }

    public VideoMatchStatus Status { get; }

    /// <summary>Set only when <see cref="Status"/> is <see cref="VideoMatchStatus.Matched"/>.</summary>
    public string? SpotifyTrackId { get; }

    /// <summary>When the search stored the match, or when the owner resolved it.</summary>
    public DateTimeOffset MatchedAt { get; }

    /// <summary>
    /// The owner accepted or rejected the candidate; false when the matcher decided. Never set while awaiting review.
    /// </summary>
    public bool ResolvedByOwner { get; }

    /// <summary>
    /// Set only while <see cref="Status"/> is <see cref="VideoMatchStatus.NeedsReview"/>, and even then null for a match
    /// stored before snapshots were kept or whose snapshot no link needed any more.
    /// </summary>
    public ReviewSnapshot? Review { get; }

    /// <summary>
    /// A NeedsReview match stored before snapshots were kept has no candidate to show the owner, so it is searched
    /// again as if it had never been searched.
    /// </summary>
    public bool IsSearchedAgain => Status == VideoMatchStatus.NeedsReview && Review is null;

    /// <summary>Waiting for the owner to accept or reject <see cref="Review"/>'s candidate.</summary>
    [MemberNotNullWhen(true, nameof(Review))]
    public bool AwaitsReview => Status == VideoMatchStatus.NeedsReview && Review is not null;

    public static VideoMatch Matched(string videoId, string spotifyTrackId, DateTimeOffset matchedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spotifyTrackId);
        return Restore(videoId, VideoMatchStatus.Matched, spotifyTrackId, matchedAt);
    }

    public static VideoMatch NeedsReview(string videoId, ReviewSnapshot review, DateTimeOffset matchedAt)
    {
        ArgumentNullException.ThrowIfNull(review);
        return Restore(videoId, VideoMatchStatus.NeedsReview, null, matchedAt, review: review);
    }

    public static VideoMatch NotFound(string videoId, DateTimeOffset matchedAt) =>
        Restore(videoId, VideoMatchStatus.NotFound, null, matchedAt);

    /// <summary>A match read back from storage.</summary>
    public static VideoMatch Restore(
        string videoId,
        VideoMatchStatus status,
        string? spotifyTrackId,
        DateTimeOffset matchedAt,
        bool resolvedByOwner = false,
        ReviewSnapshot? review = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoId);
        if ((status == VideoMatchStatus.Matched) != (spotifyTrackId is not null))
        {
            throw new ArgumentException("Exactly the matched videos have a Spotify track ID.", nameof(spotifyTrackId));
        }

        if (review is not null && status != VideoMatchStatus.NeedsReview)
        {
            throw new ArgumentException("Only a video awaiting review keeps a review snapshot.", nameof(review));
        }

        if (resolvedByOwner && status == VideoMatchStatus.NeedsReview)
        {
            throw new ArgumentException("A video awaiting review has not been resolved.", nameof(resolvedByOwner));
        }

        return new VideoMatch(videoId, status, spotifyTrackId, matchedAt.ToUniversalTime(), resolvedByOwner, review);
    }

    /// <summary>
    /// The owner's answer to the review: accepting matches the candidate's track, rejecting makes the video not found
    /// for good. Either way the snapshot is dropped. False, with nothing resolved, when the video is not awaiting
    /// review, e.g. because it was resolved already.
    /// </summary>
    public bool TryResolve(ReviewAnswer answer, DateTimeOffset resolvedAt, [NotNullWhen(true)] out VideoMatch? resolved)
    {
        if (!AwaitsReview)
        {
            resolved = null;
            return false;
        }

        resolved = answer switch
        {
            ReviewAnswer.Accept => Restore(VideoId, VideoMatchStatus.Matched, Review.Candidate.SpotifyTrackId, resolvedAt, resolvedByOwner: true),
            ReviewAnswer.Reject => Restore(VideoId, VideoMatchStatus.NotFound, null, resolvedAt, resolvedByOwner: true),
            _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, null),
        };
        return true;
    }
}

public enum VideoMatchStatus
{
    Matched,

    /// <summary>The matcher found a likely track but was not sure enough; the owner decides.</summary>
    NeedsReview,

    NotFound,
}

public enum ReviewAnswer
{
    Accept,
    Reject,
}
