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
    public void NeedsReview_Always_HasNoTrackId()
    {
        VideoMatch.NeedsReview("video", Now).SpotifyTrackId.ShouldBeNull();
    }
}
