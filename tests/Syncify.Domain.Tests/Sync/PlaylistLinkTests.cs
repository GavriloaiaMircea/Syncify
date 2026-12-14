using Microsoft.Extensions.Time.Testing;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Domain.Tests.Sync;

public sealed class PlaylistLinkTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly YouTubePlaylistId PlaylistId =
        YouTubePlaylistId.TryParse("PLOp8kZQdZGQs", out var id) ? id : throw new InvalidOperationException();

    // youTube: the playlist in order, "!" marks an unavailable entry.
    // matches: video:track for a match, video:? for needs review, video:- for not found; unlisted videos have none.
    // synced: videos the link synced before. spotify: tracks in the Spotify playlist now.
    // add: the tracks to append, in order; alreadyThere: videos to record as synced without adding.
    [Theory]
    [InlineData("a b c", "a:1 b:2 c:3", "", "", "1 2 3", "")]
    [InlineData("c a b", "a:1 b:2 c:3", "", "", "3 1 2", "")]
    [InlineData("a b c", "a:1 b:2 c:3", "", "2", "1 3", "b")]
    [InlineData("a b c", "a:1 b:2 c:3", "a b", "2", "3", "")]
    [InlineData("a b", "a:1 b:2", "a", "", "2", "")]
    [InlineData("a b a", "a:1 b:2", "", "", "1 2", "")]
    [InlineData("a b a", "a:1 b:2", "a", "", "2", "")]
    [InlineData("!a b", "a:1 b:2", "", "", "2", "")]
    [InlineData("!a b !a", "a:1 b:2", "", "", "2", "")]
    [InlineData("a b c d", "a:1 b:? c:- d:4", "", "", "1 4", "")]
    [InlineData("a b c", "a:1 c:3", "", "", "1 3", "")]
    [InlineData("a b c", "a:1 b:1 c:3", "", "", "1 3", "")]
    [InlineData("a b", "a:1 b:2", "a b", "1 2", "", "")]
    [InlineData("", "", "", "1", "", "")]
    public void PlanAdditions_Table_AddsOnlyNewMatchedTracksInYouTubeOrder(
        string youTube,
        string matches,
        string synced,
        string spotify,
        string add,
        string alreadyThere)
    {
        var link = PlaylistLink.Restore(Guid.NewGuid(), PlaylistId, "spotifyPlaylist", Now, Words(synced), null);

        var plan = link.PlanAdditions(Entries(youTube), Matches(matches), Words(spotify));

        plan.ToAdd.Select(addition => addition.SpotifyTrackId).ShouldBe(Words(add));
        plan.AlreadyInPlaylist.ShouldBe(Words(alreadyThere));
    }

    [Fact]
    public void PlanAdditions_TwoVideosMatchTheSameTrack_AddsItOnceForBoth()
    {
        var link = PlaylistLink.Create(PlaylistId, "spotifyPlaylist", new FakeTimeProvider(Now));

        var plan = link.PlanAdditions(Entries("a b c"), Matches("a:1 b:2 c:1"), []);

        plan.ToAdd.Select(addition => (addition.SpotifyTrackId, string.Join(' ', addition.VideoIds)))
            .ShouldBe([("1", "a c"), ("2", "b")]);
    }

    [Fact]
    public void PlanAdditions_AfterMarkSynced_LeavesThoseVideosOut()
    {
        var link = PlaylistLink.Create(PlaylistId, "spotifyPlaylist", new FakeTimeProvider(Now));
        link.MarkSynced(["a"]);

        var plan = link.PlanAdditions(Entries("a b"), Matches("a:1 b:2"), []);

        plan.ToAdd.Select(addition => addition.SpotifyTrackId).ShouldBe(["2"]);
        link.SyncedVideoIds.ShouldBe(["a"]);
    }

    [Fact]
    public void Create_Always_StartsEmptyWithATimeOrderedId()
    {
        var link = PlaylistLink.Create(PlaylistId, "fakePlaylistId00000002", new FakeTimeProvider(Now));

        link.Id.Version.ShouldBe(7);
        link.CreatedAt.ShouldBe(Now);
        link.SpotifyPlaylistUrl.ShouldBe(new Uri("https://open.spotify.com/playlist/fakePlaylistId00000002"));
        link.SyncedVideoIds.ShouldBeEmpty();
        link.LastRun.ShouldBeNull();
    }

    [Fact]
    public void RecordRun_Summary_BecomesTheLastRun()
    {
        var link = PlaylistLink.Create(PlaylistId, "spotifyPlaylist", new FakeTimeProvider(Now));
        var summary = new SyncRunSummary(Now, Now.AddMinutes(1), SyncRunOutcome.Completed, new SyncCounts(1, 1, 0, 0, 0, 0));

        link.RecordRun(summary);

        link.LastRun.ShouldBe(summary);
    }

    private static List<PlaylistEntry> Entries(string youTube) =>
        [.. Words(youTube).Select(word => word.StartsWith('!') ? new PlaylistEntry(word[1..], false) : new PlaylistEntry(word, true))];

    private static Dictionary<string, VideoMatch> Matches(string matches) =>
        Words(matches)
            .Select(pair => pair.Split(':'))
            .Select(pair => pair[1] switch
            {
                "?" => VideoMatch.NeedsReview(pair[0], Reviews.Snapshot(), Now),
                "-" => VideoMatch.NotFound(pair[0], Now),
                var track => VideoMatch.Matched(pair[0], track, Now),
            })
            .ToDictionary(match => match.VideoId, StringComparer.Ordinal);

    private static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // retryInMinutes: when the link may run again, relative to now; null for never rate limited.
    [Theory]
    [InlineData(null, true)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void MayRunAt_RetryNotBefore_AllowsARunOnlyFromThatTimeOn(int? retryInMinutes, bool expected)
    {
        DateTimeOffset? retryNotBefore = retryInMinutes is { } minutes ? Now.AddMinutes(minutes) : null;
        var link = PlaylistLink.Restore(Guid.NewGuid(), PlaylistId, "spotifyPlaylist", Now, [], null, retryNotBefore);

        link.MayRunAt(Now).ShouldBe(expected);
    }

    [Fact]
    public void Restore_RetryNotBeforeWithOffset_IsKeptInUtc()
    {
        var link = PlaylistLink.Restore(
            Guid.NewGuid(), PlaylistId, "spotifyPlaylist", Now, [], null, new DateTimeOffset(2026, 12, 10, 14, 0, 0, TimeSpan.FromHours(2)));

        link.RetryNotBefore.ShouldBe(Now);
        link.RetryNotBefore!.Value.Offset.ShouldBe(TimeSpan.Zero);
    }
}
