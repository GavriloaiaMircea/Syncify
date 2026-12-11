using Syncify.Domain.Sync;

namespace Syncify.Domain.Tests.Sync;

public sealed class VideoMatchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 0, 0, TimeSpan.FromHours(2));

    [Fact]
    public void Matched_TrackId_IsKeptAndTheTimeIsUtc()
    {
        var match = VideoMatch.Matched("video", "track", Now);

        match.Status.ShouldBe(VideoMatchStatus.Matched);
        match.SpotifyTrackId.ShouldBe("track");
        match.MatchedAt.ShouldBe(Now);
        match.MatchedAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Theory]
    [InlineData(VideoMatchStatus.NeedsReview)]
    [InlineData(VideoMatchStatus.NotFound)]
    public void Restore_TrackIdWithoutAMatch_Throws(VideoMatchStatus status)
    {
        Should.Throw<ArgumentException>(() => VideoMatch.Restore("video", status, "track", Now));
    }

    [Fact]
    public void Restore_MatchWithoutTrackId_Throws()
    {
        Should.Throw<ArgumentException>(() => VideoMatch.Restore("video", VideoMatchStatus.Matched, null, Now));
    }

    [Fact]
    public void NeedsReview_WithSnapshot_HasNoTrackIdAndAwaitsReview()
    {
        var match = VideoMatch.NeedsReview("video", Reviews.Snapshot(), Now);

        match.SpotifyTrackId.ShouldBeNull();
        match.Review.ShouldBe(Reviews.Snapshot());
        match.AwaitsReview.ShouldBeTrue();
        match.IsSearchedAgain.ShouldBeFalse();
        match.ResolvedByOwner.ShouldBeFalse();
    }

    [Fact]
    public void Restore_NeedsReviewWithoutSnapshot_IsSearchedAgainAndDoesNotAwaitReview()
    {
        var match = VideoMatch.Restore("video", VideoMatchStatus.NeedsReview, null, Now);

        match.IsSearchedAgain.ShouldBeTrue();
        match.AwaitsReview.ShouldBeFalse();
    }

    [Theory]
    [InlineData(VideoMatchStatus.Matched, "track")]
    [InlineData(VideoMatchStatus.NotFound, null)]
    public void Restore_SnapshotWithoutNeedsReview_Throws(VideoMatchStatus status, string? trackId)
    {
        Should.Throw<ArgumentException>(() => VideoMatch.Restore("video", status, trackId, Now, review: Reviews.Snapshot()));
    }

    [Fact]
    public void Restore_ResolvedByOwnerWhileAwaitingReview_Throws()
    {
        Should.Throw<ArgumentException>(() =>
            VideoMatch.Restore("video", VideoMatchStatus.NeedsReview, null, Now, resolvedByOwner: true, review: Reviews.Snapshot()));
    }

    [Theory]
    [InlineData(VideoMatchStatus.Matched, "track")]
    [InlineData(VideoMatchStatus.NotFound, null)]
    public void IsSearchedAgain_AnyOtherStatus_IsFalse(VideoMatchStatus status, string? trackId)
    {
        VideoMatch.Restore("video", status, trackId, Now).IsSearchedAgain.ShouldBeFalse();
    }

    [Fact]
    public void TryResolve_Accept_MatchesTheCandidatesTrackAsTheOwnersDecision()
    {
        var match = VideoMatch.NeedsReview("video", Reviews.Snapshot("candidate"), Now);
        var resolvedAt = Now.AddDays(1);

        match.TryResolve(ReviewAnswer.Accept, resolvedAt, out var resolved).ShouldBeTrue();

        resolved.ShouldBe(VideoMatch.Restore("video", VideoMatchStatus.Matched, "candidate", resolvedAt, resolvedByOwner: true));
        resolved.Review.ShouldBeNull();
        resolved.AwaitsReview.ShouldBeFalse();
    }

    [Fact]
    public void TryResolve_Reject_IsNotFoundAsTheOwnersDecision()
    {
        var match = VideoMatch.NeedsReview("video", Reviews.Snapshot(), Now);

        match.TryResolve(ReviewAnswer.Reject, Now.AddDays(1), out var resolved).ShouldBeTrue();

        resolved.Status.ShouldBe(VideoMatchStatus.NotFound);
        resolved.SpotifyTrackId.ShouldBeNull();
        resolved.ResolvedByOwner.ShouldBeTrue();
        resolved.Review.ShouldBeNull();
        resolved.IsSearchedAgain.ShouldBeFalse();
    }

    [Theory]
    [InlineData(ReviewAnswer.Accept, ReviewAnswer.Accept)]
    [InlineData(ReviewAnswer.Accept, ReviewAnswer.Reject)]
    [InlineData(ReviewAnswer.Reject, ReviewAnswer.Accept)]
    [InlineData(ReviewAnswer.Reject, ReviewAnswer.Reject)]
    public void TryResolve_ResolvedAlready_IsRefused(ReviewAnswer first, ReviewAnswer second)
    {
        VideoMatch.NeedsReview("video", Reviews.Snapshot(), Now).TryResolve(first, Now, out var resolved).ShouldBeTrue();

        resolved.TryResolve(second, Now.AddMinutes(1), out var again).ShouldBeFalse();
        again.ShouldBeNull();
    }

    [Theory]
    [InlineData(ReviewAnswer.Accept)]
    [InlineData(ReviewAnswer.Reject)]
    public void TryResolve_NotAwaitingReview_IsRefused(ReviewAnswer answer)
    {
        VideoMatch[] notAwaiting =
        [
            VideoMatch.Matched("video", "track", Now),
            VideoMatch.NotFound("video", Now),
            VideoMatch.Restore("video", VideoMatchStatus.NeedsReview, null, Now),
        ];

        foreach (var match in notAwaiting)
        {
            match.TryResolve(answer, Now, out var resolved).ShouldBeFalse(match.Status.ToString());
            resolved.ShouldBeNull();
        }
    }

    [Fact]
    public void ReviewCandidate_SameValues_AreEqualAndLinkToSpotify()
    {
        var candidate = new ReviewCandidate("fakeTrack0000000000001", "Fake Song", ["Fake Artist", "Other Fake"], TimeSpan.FromSeconds(200));
        var copy = new ReviewCandidate("fakeTrack0000000000001", "Fake Song", new List<string> { "Fake Artist", "Other Fake" }, TimeSpan.FromSeconds(200));

        copy.ShouldBe(candidate);
        copy.GetHashCode().ShouldBe(candidate.GetHashCode());
        candidate.ShouldNotBe(new ReviewCandidate("fakeTrack0000000000001", "Fake Song", ["Other Fake", "Fake Artist"], TimeSpan.FromSeconds(200)));
        candidate.SpotifyTrackUrl.ShouldBe(new Uri("https://open.spotify.com/track/fakeTrack0000000000001"));
    }
}
