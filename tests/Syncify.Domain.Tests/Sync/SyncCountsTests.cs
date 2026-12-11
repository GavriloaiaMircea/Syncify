using Syncify.Domain.Sync;

namespace Syncify.Domain.Tests.Sync;

public sealed class SyncCountsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Of_MixedPlaylist_CountsEachDistinctVideoOnce()
    {
        PlaylistEntry[] entries =
        [
            new("a", true), new("b", true), new("c", true), new("d", true), new("e", false),
            new("a", true), new("e", false), new("f", true),
        ];
        var matches = new Dictionary<string, VideoMatch>
        {
            ["a"] = VideoMatch.Matched("a", "1", Now),
            ["b"] = VideoMatch.NeedsReview("b", Reviews.Snapshot(), Now),
            ["c"] = VideoMatch.NotFound("c", Now),
            ["e"] = VideoMatch.Matched("e", "5", Now),
        };

        var counts = SyncCounts.Of(entries, matches, added: 1);

        counts.ShouldBe(new SyncCounts(Added: 1, Matched: 1, NeedsReview: 1, NotFound: 1, Unavailable: 1, StillToSearch: 2));
    }

    [Fact]
    public void Of_VideoBothAvailableAndUnavailable_CountsItAsAvailable()
    {
        var counts = SyncCounts.Of([new("a", false), new("a", true)], new Dictionary<string, VideoMatch>(), added: 0);

        counts.Unavailable.ShouldBe(0);
        counts.StillToSearch.ShouldBe(1);
    }
}
