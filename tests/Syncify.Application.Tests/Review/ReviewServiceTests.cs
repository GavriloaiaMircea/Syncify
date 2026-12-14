using Syncify.Application.Tests.Fakes;
using Syncify.Application.Tests.Sync;
using Syncify.Application.YouTube;
using Syncify.Domain.Sync;
using static Syncify.Application.Tests.Sync.SyncTestBed;

namespace Syncify.Application.Tests.Review;

/// <summary>
/// Reviews from the search to the owner's answer and the next sync, against the fake store. The store's own rules
/// (transactions, what an unlink deletes) are tested on Postgres in Infrastructure.
/// </summary>
public sealed class ReviewServiceTests : IDisposable
{
    private SyncTestBed bed = new();

    public void Dispose() => bed.Dispose();

    [Fact]
    public async Task SyncAsync_AmbiguousMatch_StoresASnapshotOfTheVideoAndTheCandidate()
    {
        Use(new SyncTestBed(Song(0), Song(1)).Matches(0).Ambiguous(1));
        var link = await bed.LinkAsync();

        await bed.SyncAsync(link.Id);

        var match = bed.Store.Matches[Song(1).VideoId];
        match.Status.ShouldBe(VideoMatchStatus.NeedsReview);
        match.Review.ShouldBe(new ReviewSnapshot(
            "Artist 1 - Song 1",
            "Label",
            new ReviewCandidate("t1", "Song 1 - Remix", ["Artist 1"], TimeSpan.FromSeconds(180))));
        bed.Store.ReviewVideos[link.Id].ShouldBe(new Dictionary<string, int> { [Song(1).VideoId] = 1 });
        bed.Store.Matches[Song(0).VideoId].Review.ShouldBeNull();
    }

    [Fact]
    public async Task ListAsync_TwoVideosAwaitingReview_ReturnsThemInPlaylistOrderWithTheirPlaylist()
    {
        // Listed in YouTube order 3, 1, but at positions 3 and 1.
        Use(new SyncTestBed(Song(3), Song(1), Song(2)).Ambiguous(1, 3));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);

        var reviews = await bed.ReviewService().ListAsync(CancellationToken.None);

        reviews.Select(review => review.VideoId).ShouldBe([Song(1).VideoId, Song(3).VideoId]);
        var first = reviews[0];
        first.Snapshot.Candidate.SpotifyTrackId.ShouldBe("t1");
        first.YouTubeVideoUrl.ShouldBe(new Uri($"https://www.youtube.com/watch?v={Song(1).VideoId}"));
        first.FoundAt.ShouldBe(Now);
        var playlist = first.Playlists.ShouldHaveSingleItem();
        playlist.LinkId.ShouldBe(link.Id);
        playlist.YouTubePlaylistId.ShouldBe(link.YouTubePlaylistId);
        playlist.Position.ShouldBe(1);
    }

    [Fact]
    public async Task SyncAsync_NeedsReviewStoredWithoutSnapshot_SearchesItAgainAndStoresTheSnapshot()
    {
        Use(new SyncTestBed(Song(1)).Ambiguous(1));
        var link = await bed.LinkAsync();
        bed.Store.Matches[Song(1).VideoId] = VideoMatch.Restore(Song(1).VideoId, VideoMatchStatus.NeedsReview, null, Now.AddDays(-1));
        (await bed.ReviewService().ListAsync(CancellationToken.None)).ShouldBeEmpty();

        var result = await bed.SyncAsync(link.Id);

        bed.Search.Queries.ShouldContain(StrictQuery(1));
        bed.Store.Matches[Song(1).VideoId].AwaitsReview.ShouldBeTrue();
        result.Summary!.Counts!.NeedsReview.ShouldBe(1);
        (await bed.ReviewService().ListAsync(CancellationToken.None)).ShouldHaveSingleItem().VideoId.ShouldBe(Song(1).VideoId);
    }

    [Fact]
    public async Task SyncAsync_NeedsReviewStoredWithoutSnapshotNowMatches_AddsTheTrack()
    {
        Use(new SyncTestBed(Song(1)).Matches(1));
        var link = await bed.LinkAsync();
        bed.Store.Matches[Song(1).VideoId] = VideoMatch.Restore(Song(1).VideoId, VideoMatchStatus.NeedsReview, null, Now.AddDays(-1));

        var result = await bed.SyncAsync(link.Id);

        result.Summary!.Counts.ShouldBe(new SyncCounts(Added: 1, Matched: 1, NeedsReview: 0, NotFound: 0, Unavailable: 0, StillToSearch: 0));
        bed.SpotifyPlaylist(link).ShouldBe([Uri(1)]);
    }

    [Fact]
    public async Task ResolveAsync_AcceptThenSync_AddsTheCandidateWithoutSearchingAgain()
    {
        Use(new SyncTestBed(Song(0), Song(1)).Matches(0).Ambiguous(1));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        bed.SpotifyPlaylist(link).ShouldBe([Uri(0)]);
        var searches = bed.Search.Queries.Count;
        var addRequests = bed.Playlists.AddRequests.Count;
        bed.Time.Advance(TimeSpan.FromHours(1));

        var accepted = await bed.ReviewService().ResolveAsync(Song(1).VideoId, ReviewAnswer.Accept, CancellationToken.None);

        accepted.ShouldBeTrue();
        bed.Playlists.AddRequests.Count.ShouldBe(addRequests);
        bed.Store.Matches[Song(1).VideoId].ShouldBe(
            VideoMatch.Restore(Song(1).VideoId, VideoMatchStatus.Matched, "t1", Now.AddHours(1), resolvedByOwner: true));
        bed.Store.Snapshots.ShouldBeEmpty();
        (await bed.ReviewService().ListAsync(CancellationToken.None)).ShouldBeEmpty();

        var result = await bed.SyncAsync(link.Id);

        result.Summary!.Counts.ShouldBe(new SyncCounts(Added: 1, Matched: 2, NeedsReview: 0, NotFound: 0, Unavailable: 0, StillToSearch: 0));
        bed.SpotifyPlaylist(link).ShouldBe([Uri(0), Uri(1)]);
        bed.Search.Queries.Count.ShouldBe(searches);
        bed.Store.ReviewVideos[link.Id].ShouldBeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_Reject_IsOwnerDecidedNotFoundAndNeverSearchedAgain()
    {
        Use(new SyncTestBed(Song(1)).Ambiguous(1));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        var searches = bed.Search.Queries.Count;

        var rejected = await bed.ReviewService().ResolveAsync(Song(1).VideoId, ReviewAnswer.Reject, CancellationToken.None);
        var first = await bed.SyncAsync(link.Id);
        var second = await bed.SyncAsync(link.Id);

        rejected.ShouldBeTrue();
        var match = bed.Store.Matches[Song(1).VideoId];
        match.Status.ShouldBe(VideoMatchStatus.NotFound);
        match.ResolvedByOwner.ShouldBeTrue();
        bed.Store.Snapshots.ShouldBeEmpty();
        bed.Store.ReviewVideos[link.Id].ShouldBeEmpty();
        bed.Search.Queries.Count.ShouldBe(searches);
        bed.SpotifyPlaylist(link).ShouldBeEmpty();
        foreach (var run in new[] { first, second })
        {
            run.Summary!.Counts.ShouldBe(new SyncCounts(Added: 0, Matched: 0, NeedsReview: 0, NotFound: 1, Unavailable: 0, StillToSearch: 0));
        }
    }

    [Theory]
    [InlineData(ReviewAnswer.Accept)]
    [InlineData(ReviewAnswer.Reject)]
    public async Task ResolveAsync_VideoNotAwaitingReview_ReturnsFalseAndChangesNothing(ReviewAnswer answer)
    {
        Use(new SyncTestBed(Song(0), Song(2)).Matches(0));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        bed.Store.Matches["legacy"] = VideoMatch.Restore("legacy", VideoMatchStatus.NeedsReview, null, Now);
        var before = bed.Store.Matches.ToDictionary();

        foreach (var videoId in new[] { "unknown", Song(0).VideoId, Song(2).VideoId, "legacy" })
        {
            (await bed.ReviewService().ResolveAsync(videoId, answer, CancellationToken.None)).ShouldBeFalse(videoId);
        }

        bed.Store.Matches.ShouldBe(before);
    }

    [Theory]
    [InlineData(ReviewAnswer.Accept)]
    [InlineData(ReviewAnswer.Reject)]
    public async Task ResolveAsync_Twice_RefusesTheSecondAnswer(ReviewAnswer second)
    {
        Use(new SyncTestBed(Song(1)).Ambiguous(1));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        (await bed.ReviewService().ResolveAsync(Song(1).VideoId, ReviewAnswer.Reject, CancellationToken.None)).ShouldBeTrue();

        var again = await bed.ReviewService().ResolveAsync(Song(1).VideoId, second, CancellationToken.None);

        again.ShouldBeFalse();
        bed.Store.Matches[Song(1).VideoId].Status.ShouldBe(VideoMatchStatus.NotFound);
    }

    [Fact]
    public async Task DisconnectAsync_VideosAwaitingReview_DeletesTheirSnapshots()
    {
        Use(new SyncTestBed(Song(1)).Ambiguous(1));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        bed.Store.Snapshots.ShouldNotBeEmpty();

        await bed.ConnectionService().DisconnectAsync(CancellationToken.None);

        bed.Store.Snapshots.ShouldBeEmpty();
        bed.Store.Matches.ShouldBeEmpty();
        bed.Store.ReviewVideos.ShouldBeEmpty();
        (await bed.ReviewService().ListAsync(CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    public async Task UnlinkAsync_OnlyLinkWithTheVideo_DeletesTheSnapshotButKeepsTheMatchWithoutSpotifyData()
    {
        Use(new SyncTestBed(Song(1)).Ambiguous(1));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);

        await bed.UnlinkService().UnlinkAsync(link.Id, CancellationToken.None);

        bed.Store.Snapshots.ShouldBeEmpty();
        bed.Store.Matches[Song(1).VideoId].IsSearchedAgain.ShouldBeTrue();
        (await bed.ReviewService().ListAsync(CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    public async Task SyncAsync_VideoAwaitingReviewRemovedFromThePlaylist_DeletesItsSnapshot()
    {
        Use(new SyncTestBed(Song(0), Song(1)).Matches(0).Ambiguous(1));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        bed.YouTube.Result = YouTubePlaylistResult.Success(new YouTubePlaylist(
            FakeYouTubeClient.PlaylistId, "Test playlist", "Me", [Song(0)]));

        await bed.SyncAsync(link.Id);

        bed.Store.Snapshots.ShouldBeEmpty();
        bed.Store.ReviewVideos[link.Id].ShouldBeEmpty();
    }

    private void Use(SyncTestBed replacement)
    {
        bed.Dispose();
        bed = replacement;
    }
}
