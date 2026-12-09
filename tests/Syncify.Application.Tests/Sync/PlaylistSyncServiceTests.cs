using Syncify.Application.Spotify.Playlists;
using Syncify.Application.Sync;
using Syncify.Application.Tests.Fakes;
using Syncify.Application.YouTube;
using Syncify.Domain.Sync;
using static Syncify.Application.Tests.Sync.SyncTestBed;

namespace Syncify.Application.Tests.Sync;

public sealed class PlaylistSyncServiceTests : IDisposable
{
    private SyncTestBed bed = new();

    public void Dispose() => bed.Dispose();

    [Fact]
    public async Task SyncAsync_NewLink_AddsMatchedTracksInYouTubeOrderAndStoresEachOutcome()
    {
        // 0 and 3 match; 1 finds a near-miss (needs review); 2 finds nothing; 4 is deleted.
        Use(new SyncTestBed(Song(0), Song(1), Song(2), Song(3), FakeYouTubeClient.DeletedVideo(4)).Matches(0, 3));
        bed.Search.Returns("track:song 1 artist:artist 1", FakeSpotifyClient.Track("t1", "Song 1 - Remix", "Artist 1"));
        var link = await bed.LinkAsync();
        bed.Time.Advance(TimeSpan.FromMinutes(1));

        var result = await bed.SyncAsync(link.Id);

        result.Status.ShouldBe(PlaylistSyncStatus.Completed);
        bed.SpotifyPlaylist(link).ShouldBe([Uri(0), Uri(3)]);
        bed.Store.Matches.Values.Select(match => (match.VideoId, match.Status, match.SpotifyTrackId)).ShouldBe(
            [
                (Song(0).VideoId, VideoMatchStatus.Matched, "t0"),
                (Song(1).VideoId, VideoMatchStatus.NeedsReview, null),
                (Song(2).VideoId, VideoMatchStatus.NotFound, null),
                (Song(3).VideoId, VideoMatchStatus.Matched, "t3"),
            ],
            ignoreOrder: true);
        bed.Store.SyncedVideos[link.Id].ShouldBe([Song(0).VideoId, Song(3).VideoId], ignoreOrder: true);

        var summary = result.Summary.ShouldNotBeNull();
        summary.ShouldBe(new SyncRunSummary(Now.AddMinutes(1), Now.AddMinutes(1), SyncRunOutcome.Completed, new SyncCounts(
            Added: 2, Matched: 2, NeedsReview: 1, NotFound: 1, Unavailable: 1, StillToSearch: 0)));
        bed.Store.LastRuns[link.Id].ShouldBe(summary);
    }

    [Fact]
    public async Task SyncAsync_SecondRun_SearchesNothingAndAddsNothing()
    {
        Use(new SyncTestBed(Song(0), Song(1), Song(2)).Matches(0, 1));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        var searchesAfterFirstRun = bed.Search.Queries.Count;

        var second = await bed.SyncAsync(link.Id);

        second.Status.ShouldBe(PlaylistSyncStatus.Completed);
        second.Summary!.Counts.ShouldBe(new SyncCounts(Added: 0, Matched: 2, NeedsReview: 0, NotFound: 1, Unavailable: 0, StillToSearch: 0));
        bed.Search.Queries.Count.ShouldBe(searchesAfterFirstRun);
        bed.Playlists.AddRequests.Count.ShouldBe(1);
        bed.SpotifyPlaylist(link).ShouldBe([Uri(0), Uri(1)]);
    }

    [Fact]
    public async Task SyncAsync_RateLimited_KeepsWhatWasSearchedAndAddsNothingYet()
    {
        Use(new SyncTestBed([.. Enumerable.Range(0, 10).Select(Song)]).Matches([.. Enumerable.Range(0, 10)]));
        bed.Search.RateLimits(StrictQuery(5), TimeSpan.FromHours(24));
        var link = await bed.LinkAsync();

        var result = await bed.SyncAsync(link.Id);

        result.Status.ShouldBe(PlaylistSyncStatus.RateLimited);
        result.RetryAfter.ShouldBe(TimeSpan.FromHours(24));
        var counts = result.Summary!.Counts.ShouldNotBeNull();
        counts.Added.ShouldBe(0);
        counts.Matched.ShouldBe(bed.Store.Matches.Count);
        counts.StillToSearch.ShouldBe(10 - bed.Store.Matches.Count);
        counts.StillToSearch.ShouldBeGreaterThan(0);
        bed.Store.Matches.Keys.ShouldContain(Song(4).VideoId);
        bed.Store.Matches.Keys.ShouldNotContain(Song(5).VideoId);
        bed.Store.LastRuns[link.Id].Outcome.ShouldBe(SyncRunOutcome.RateLimited);
        bed.Playlists.AddRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task SyncAsync_AfterRateLimit_ResumesWithoutSearchingStoredVideosAgain()
    {
        Use(new SyncTestBed([.. Enumerable.Range(0, 10).Select(Song)]).Matches([.. Enumerable.Range(0, 10)]));
        bed.Search.RateLimits(StrictQuery(5), TimeSpan.FromHours(24));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        var searchedInFirstRun = bed.Store.Matches.Keys.ToList();
        bed.Matches(5);

        var result = await bed.SyncAsync(link.Id);

        result.Status.ShouldBe(PlaylistSyncStatus.Completed);
        foreach (var n in Enumerable.Range(0, 10))
        {
            // Video 5 was asked once in each run; every other video exactly once in all.
            bed.Search.Queries.Count(query => query == StrictQuery(n)).ShouldBe(n == 5 ? 2 : 1, $"video {n}");
        }

        searchedInFirstRun.ShouldNotBeEmpty();
        bed.SpotifyPlaylist(link).ShouldBe([.. Enumerable.Range(0, 10).Select(Uri)]);
        result.Summary!.Counts!.Added.ShouldBe(10);
    }

    [Fact]
    public async Task SyncAsync_TrackRemovedByTheOwner_IsNotAddedAgain()
    {
        Use(new SyncTestBed(Song(0), Song(1)).Matches(0, 1));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        bed.Playlists.Playlists[link.SpotifyPlaylistId].Remove(Uri(0));

        var result = await bed.SyncAsync(link.Id);

        result.Summary!.Counts!.Added.ShouldBe(0);
        bed.SpotifyPlaylist(link).ShouldBe([Uri(1)]);
    }

    [Fact]
    public async Task SyncAsync_NewVideosInYouTube_AppendsOnlyThose()
    {
        Use(new SyncTestBed(Song(0), Song(1)).Matches(0, 1, 2));
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        bed.YouTube.Result = YouTubePlaylistResult.Success(new YouTubePlaylist(
            FakeYouTubeClient.PlaylistId, "Test playlist", "Me", [Song(2), Song(0), Song(1)]));

        var result = await bed.SyncAsync(link.Id);

        result.Summary!.Counts!.Added.ShouldBe(1);
        bed.SpotifyPlaylist(link).ShouldBe([Uri(0), Uri(1), Uri(2)]);
    }

    [Fact]
    public async Task SyncAsync_SecondAddBatchFails_KeepsTheFirstBatchRecordedAndAddsOnlyTheRestNextTime()
    {
        var numbers = Enumerable.Range(0, 150).ToArray();
        Use(new SyncTestBed([.. numbers.Select(Song)]).Matches(numbers));
        var link = await bed.LinkAsync();
        bed.Playlists.AddFailure = (1, SpotifyPlaylistResult<string>.RateLimited(TimeSpan.FromSeconds(30)));

        var failed = await bed.SyncAsync(link.Id);

        failed.Status.ShouldBe(PlaylistSyncStatus.RateLimited);
        failed.RetryAfter.ShouldBe(TimeSpan.FromSeconds(30));
        failed.Summary!.Counts!.Added.ShouldBe(100);
        bed.Store.SyncedVideos[link.Id].ShouldBe([.. numbers.Take(100).Select(n => Song(n).VideoId)], ignoreOrder: true);
        bed.SpotifyPlaylist(link).Count.ShouldBe(100);

        bed.Playlists.AddFailure = null;
        var resumed = await bed.SyncAsync(link.Id);

        resumed.Status.ShouldBe(PlaylistSyncStatus.Completed);
        resumed.Summary!.Counts!.Added.ShouldBe(50);
        bed.SpotifyPlaylist(link).ShouldBe([.. numbers.Select(Uri)]);
    }

    [Fact]
    public async Task SyncAsync_AddWasAppliedButNotRecorded_FindsItInThePlaylistInsteadOfAddingItTwice()
    {
        Use(new SyncTestBed(Song(0), Song(1)).Matches(0, 1));
        var link = await bed.LinkAsync();
        bed.Playlists.Playlists[link.SpotifyPlaylistId].Add(Uri(0));

        var result = await bed.SyncAsync(link.Id);

        result.Summary!.Counts!.Added.ShouldBe(1);
        bed.SpotifyPlaylist(link).ShouldBe([Uri(0), Uri(1)]);
        bed.Store.SyncedVideos[link.Id].ShouldBe([Song(0).VideoId, Song(1).VideoId], ignoreOrder: true);
    }

    [Theory]
    [InlineData(SpotifyPlaylistError.NotFound, PlaylistSyncStatus.SpotifyPlaylistMissing)]
    [InlineData(SpotifyPlaylistError.Forbidden, PlaylistSyncStatus.SpotifyPlaylistForbidden)]
    [InlineData(SpotifyPlaylistError.ReconnectRequired, PlaylistSyncStatus.ReconnectRequired)]
    public async Task SyncAsync_SpotifyPlaylistCannotBeRead_ReportsItAndNeitherAddsNorRecreates(
        SpotifyPlaylistError error,
        PlaylistSyncStatus expected)
    {
        Use(new SyncTestBed(Song(0)).Matches(0));
        var link = await bed.LinkAsync();
        bed.Playlists.ReadFailure = SpotifyPlaylistResult<IReadOnlyList<string>>.Failure(error);

        var result = await bed.SyncAsync(link.Id);

        result.Status.ShouldBe(expected);
        result.Summary!.Counts!.Matched.ShouldBe(1);
        bed.Store.LastRuns[link.Id].ShouldBe(result.Summary);
        bed.Playlists.Creates.ShouldBe(1);
        bed.Playlists.AddRequests.ShouldBeEmpty();
        bed.Store.Matches.Keys.ShouldBe([Song(0).VideoId]);
    }

    [Fact]
    public async Task SyncAsync_SpotifyPlaylistDeleted_ReturnsSpotifyPlaylistMissing()
    {
        Use(new SyncTestBed(Song(0)).Matches(0));
        var link = await bed.LinkAsync();
        bed.Playlists.Playlists.Remove(link.SpotifyPlaylistId);

        var result = await bed.SyncAsync(link.Id);

        result.Status.ShouldBe(PlaylistSyncStatus.SpotifyPlaylistMissing);
        bed.Playlists.Creates.ShouldBe(1);
    }

    [Theory]
    [InlineData(YouTubeError.NotFound)]
    [InlineData(YouTubeError.QuotaExceeded)]
    public async Task SyncAsync_YouTubePlaylistCannotBeRead_ReturnsTheErrorAndStoresTheRun(YouTubeError error)
    {
        Use(new SyncTestBed(Song(0)));
        var link = await bed.LinkAsync();
        bed.YouTube.Result = YouTubePlaylistResult.Failure(error);

        var result = await bed.SyncAsync(link.Id);

        result.Status.ShouldBe(PlaylistSyncStatus.YouTubeFailed);
        result.YouTubeError.ShouldBe(error);
        result.Summary!.Counts.ShouldBeNull();
        bed.Store.LastRuns[link.Id].Outcome.ShouldBe(SyncRunOutcome.YouTubeFailed);
        bed.Search.Queries.ShouldBeEmpty();
    }

    [Fact]
    public async Task SyncAsync_NotConnected_ReturnsNotConnectedWithoutReadingOrSearching()
    {
        Use(new SyncTestBed(Song(0)).Matches(0));
        var link = await bed.LinkAsync();
        bed.Connections.Connection = null;
        bed.AccessToken.Clear();

        var result = await bed.SyncAsync(link.Id);

        result.Status.ShouldBe(PlaylistSyncStatus.NotConnected);
        result.Summary!.Outcome.ShouldBe(SyncRunOutcome.NotConnected);
        bed.YouTube.Reads.ShouldBe(1);
        bed.Search.Queries.ShouldBeEmpty();
    }

    [Fact]
    public async Task SyncAsync_UnknownLink_ReturnsLinkNotFound()
    {
        var result = await bed.SyncAsync(Guid.NewGuid());

        result.Status.ShouldBe(PlaylistSyncStatus.LinkNotFound);
        result.Summary.ShouldBeNull();
    }

    [Fact]
    public async Task SyncAsync_SameLinkWhileRunning_ReturnsAlreadyRunningAndStartsNoSecondRun()
    {
        Use(new SyncTestBed(Song(0)).Matches(0));
        var link = await bed.LinkAsync();
        var (readReached, releaseRead) = bed.YouTube.HoldReads();
        var readsBefore = bed.YouTube.Reads;
        var first = bed.SyncAsync(link.Id);
        await readReached.WaitAsync(TimeSpan.FromSeconds(5));

        var second = await bed.SyncAsync(link.Id);

        second.Status.ShouldBe(PlaylistSyncStatus.AlreadyRunning);
        bed.YouTube.Reads.ShouldBe(readsBefore + 1);
        releaseRead();
        (await first.WaitAsync(TimeSpan.FromSeconds(5))).Status.ShouldBe(PlaylistSyncStatus.Completed);
        bed.Playlists.AddRequests.Count.ShouldBe(1);

        (await bed.SyncAsync(link.Id)).Status.ShouldBe(PlaylistSyncStatus.Completed);
    }

    [Fact]
    public async Task SyncAsync_SameVideoTwiceInYouTube_AddsItOnce()
    {
        Use(new SyncTestBed(Song(0), Song(1), Song(0) with { Position = 2 }).Matches(0, 1));
        var link = await bed.LinkAsync();

        var result = await bed.SyncAsync(link.Id);

        bed.SpotifyPlaylist(link).ShouldBe([Uri(0), Uri(1)]);
        bed.Search.Queries.Count(query => query == StrictQuery(0)).ShouldBe(1);
        result.Summary!.Counts!.Matched.ShouldBe(2);
    }

    [Fact]
    public async Task SyncAsync_Cancelled_ThrowsAndKeepsTheStoredMatches()
    {
        Use(new SyncTestBed(Song(0)).Matches(0));
        var link = await bed.LinkAsync();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => bed.SyncService().SyncAsync(link.Id, cancellation.Token));

        bed.Store.LastRuns.ShouldBeEmpty();
        (await bed.SyncAsync(link.Id)).Status.ShouldBe(PlaylistSyncStatus.Completed);
    }

    private void Use(SyncTestBed testBed)
    {
        bed.Dispose();
        bed = testBed;
    }
}
