using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Syncify.Application.Review;
using Syncify.Application.Spotify;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Sync;
using Syncify.Domain.Playlists;
using Syncify.Domain.Spotify;
using Syncify.Domain.Sync;
using Syncify.Infrastructure.Persistence;
using Syncify.TestSupport;

namespace Syncify.Infrastructure.Tests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class PlaylistSyncStoreTests(PostgresFixture postgres) : IAsyncLifetime
{
    // Microsecond-free, because Postgres keeps timestamps to the microsecond.
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 30, 15, TimeSpan.Zero);

    private static readonly YouTubePlaylistId PlaylistId = Parse("PLOp8kZQdZGQs");

    // Where a match that does not await review was found does not matter: it is not recorded.
    private static readonly LinkPosition NoLink = new(Guid.Empty, 0);

    private readonly FakeTimeProvider time = new(Now);
    private string connectionString = null!;
    private ServiceProvider services = null!;

    public async Task InitializeAsync()
    {
        connectionString = await postgres.CreateDatabaseAsync();
        services = PersistenceServices.Create(connectionString);
        await services.MigrateDatabaseAsync(CancellationToken.None);
    }

    public async Task DisposeAsync() => await services.DisposeAsync();

    [Fact]
    public async Task AddLinkAsync_ThenGetAndFind_RoundTripsEveryField()
    {
        var link = PlaylistLink.Create(PlaylistId, "spotifyPlaylist1", time);
        await UseStoreAsync(store => store.AddLinkAsync(link, CancellationToken.None));

        var byId = await UseStoreAsync(store => store.GetLinkAsync(link.Id, CancellationToken.None));
        var byYouTube = await UseStoreAsync(store => store.FindLinkAsync(PlaylistId, CancellationToken.None));

        foreach (var loaded in new[] { byId, byYouTube })
        {
            loaded.ShouldNotBeNull();
            loaded.Id.ShouldBe(link.Id);
            loaded.YouTubePlaylistId.ShouldBe(PlaylistId);
            loaded.SpotifyPlaylistId.ShouldBe("spotifyPlaylist1");
            loaded.CreatedAt.ShouldBe(Now);
            loaded.SyncedVideoIds.ShouldBeEmpty();
            loaded.LastRun.ShouldBeNull();
        }
    }

    [Fact]
    public async Task GetAndFind_NothingStored_ReturnNull()
    {
        (await UseStoreAsync(store => store.GetLinkAsync(Guid.NewGuid(), CancellationToken.None))).ShouldBeNull();
        (await UseStoreAsync(store => store.FindLinkAsync(PlaylistId, CancellationToken.None))).ShouldBeNull();
    }

    [Fact]
    public async Task AddLinkAsync_SameYouTubePlaylistTwice_IsRejectedByTheDatabase()
    {
        await UseStoreAsync(store => store.AddLinkAsync(PlaylistLink.Create(PlaylistId, "first", time), CancellationToken.None));

        var error = await Should.ThrowAsync<DbUpdateException>(() => UseStoreAsync(store =>
            store.AddLinkAsync(PlaylistLink.Create(PlaylistId, "second", time), CancellationToken.None)));

        error.InnerException.ShouldBeOfType<PostgresException>().SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        (await CountRowsAsync("playlist_links")).ShouldBe(1);
    }

    [Fact]
    public async Task AddSyncedVideosAsync_RepeatedVideos_StoresEachOnce()
    {
        var link = await AddLinkAsync();

        await UseStoreAsync(store => store.AddSyncedVideosAsync(link.Id, ["v1", "v2"], Now, CancellationToken.None));
        await UseStoreAsync(store => store.AddSyncedVideosAsync(link.Id, ["v2", "v3"], Now.AddMinutes(1), CancellationToken.None));
        await UseStoreAsync(store => store.AddSyncedVideosAsync(link.Id, [], Now, CancellationToken.None));

        var loaded = await UseStoreAsync(store => store.GetLinkAsync(link.Id, CancellationToken.None));
        loaded!.SyncedVideoIds.ShouldBe(["v1", "v2", "v3"], ignoreOrder: true);
        (await ScalarAsync<DateTime>("SELECT synced_at FROM playlist_link_videos WHERE youtube_video_id = 'v2'"))
            .ShouldBe(Now.UtcDateTime);
    }

    [Fact]
    public async Task SaveLastRunAsync_WithCounts_RoundTrips()
    {
        var link = await AddLinkAsync();
        var summary = new SyncRunSummary(Now, Now.AddSeconds(42), SyncRunOutcome.RateLimited, new SyncCounts(
            Added: 1, Matched: 2, NeedsReview: 3, NotFound: 4, Unavailable: 5, StillToSearch: 6));

        await UseStoreAsync(store => store.SaveLastRunAsync(link.Id, summary, CancellationToken.None));

        (await UseStoreAsync(store => store.GetLinkAsync(link.Id, CancellationToken.None)))!.LastRun.ShouldBe(summary);
        (await ScalarAsync<string>("SELECT last_run_outcome FROM playlist_links")).ShouldBe("RateLimited");
    }

    [Fact]
    public async Task SaveLastRunAsync_WithoutCounts_ReplacesTheLastRun()
    {
        var link = await AddLinkAsync();
        await UseStoreAsync(store => store.SaveLastRunAsync(
            link.Id,
            new SyncRunSummary(Now, Now, SyncRunOutcome.Completed, new SyncCounts(1, 1, 0, 0, 0, 0)),
            CancellationToken.None));
        var summary = new SyncRunSummary(Now.AddDays(1), Now.AddDays(1), SyncRunOutcome.YouTubeFailed, null);

        await UseStoreAsync(store => store.SaveLastRunAsync(link.Id, summary, CancellationToken.None));

        (await UseStoreAsync(store => store.GetLinkAsync(link.Id, CancellationToken.None)))!.LastRun.ShouldBe(summary);
    }

    [Fact]
    public async Task AddMatchAsync_EveryStatus_RoundTripsWithTheReviewSnapshot()
    {
        var link = await AddLinkAsync();
        VideoMatch[] matches =
        [
            VideoMatch.Matched("v1", "fakeTrack0000000000001", Now),
            VideoMatch.NeedsReview("v2", Snapshot("fakeTrack0000000000002"), Now),
            VideoMatch.NotFound("v3", Now),
        ];
        foreach (var match in matches)
        {
            await UseStoreAsync(store => store.AddMatchAsync(match, new LinkPosition(link.Id, 4), CancellationToken.None));
        }

        var loaded = await UseStoreAsync(store => store.GetMatchesAsync(["v1", "v2", "v3", "v4"], CancellationToken.None));

        loaded.Values.ShouldBe(matches, ignoreOrder: true);
        loaded["v2"].Review.ShouldBe(Snapshot("fakeTrack0000000000002"));
        loaded.Keys.ShouldNotContain("v4");
        (await CountRowsAsync("review_snapshots")).ShouldBe(1);
        (await ScalarAsync<int>($"SELECT position FROM link_review_videos WHERE link_id = '{link.Id}' AND youtube_video_id = 'v2'")).ShouldBe(4);
        (await CountRowsAsync("link_review_videos")).ShouldBe(1);
    }

    [Fact]
    public async Task AddMatchAsync_NeedsReviewStoredWithoutSnapshot_IsReplacedByTheNewSearch()
    {
        var link = await AddLinkAsync();
        await ExecuteAsync("INSERT INTO video_matches (youtube_video_id, status, matched_at, resolved_by_owner) VALUES ('legacy', 'NeedsReview', now(), false)");
        var stored = await UseStoreAsync(store => store.GetMatchesAsync(["legacy"], CancellationToken.None));
        stored["legacy"].IsSearchedAgain.ShouldBeTrue();
        var again = VideoMatch.NeedsReview("legacy", Snapshot("fakeTrack0000000000003"), Now);

        await UseStoreAsync(store => store.AddMatchAsync(again, new LinkPosition(link.Id, 0), CancellationToken.None));

        (await UseStoreAsync(store => store.GetMatchesAsync(["legacy"], CancellationToken.None)))["legacy"].ShouldBe(again);
    }

    [Fact]
    public async Task AddMatchAsync_VideoAwaitingReviewWithSnapshot_KeepsTheFirstMatchAndSnapshot()
    {
        var link = await AddLinkAsync();
        var first = VideoMatch.NeedsReview("v1", Snapshot("fakeTrack0000000000001"), Now);
        await UseStoreAsync(store => store.AddMatchAsync(first, new LinkPosition(link.Id, 0), CancellationToken.None));

        await UseStoreAsync(store => store.AddMatchAsync(
            VideoMatch.NeedsReview("v1", Snapshot("fakeTrack0000000000002"), Now.AddDays(1)), new LinkPosition(link.Id, 0), CancellationToken.None));
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.Matched("v1", "fakeTrack0000000000003", Now.AddDays(1)), NoLink, CancellationToken.None));

        (await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None)))["v1"].ShouldBe(first);
        (await CountRowsAsync("review_snapshots")).ShouldBe(1);
    }

    [Fact]
    public async Task ListReviewsAsync_VideosInTwoLinks_OrdersByOldestLinkThenPositionAndListsEveryLink()
    {
        var older = await AddLinkAsync();
        time.Advance(TimeSpan.FromMinutes(1));
        var newer = PlaylistLink.Create(Parse("PLsecondPlaylist01"), "spotifyPlaylist2", time);
        await UseStoreAsync(store => store.AddLinkAsync(newer, CancellationToken.None));

        // "late" was found first but sits further down; "onlyNewer" is only in the newer link; "shared" is in both.
        await AddReviewAsync("late", older.Id, 9, Now);
        await AddReviewAsync("onlyNewer", newer.Id, 0, Now.AddSeconds(1));
        await AddReviewAsync("shared", newer.Id, 5, Now.AddSeconds(2));
        await UseStoreAsync(store => store.SaveReviewVideosAsync(
            older.Id, new Dictionary<string, int> { ["late"] = 9, ["shared"] = 2 }, CancellationToken.None));

        var reviews = await UseStoreAsync(store => store.ListReviewsAsync(CancellationToken.None));

        reviews.Select(review => review.VideoId).ShouldBe(["shared", "late", "onlyNewer"]);
        reviews[0].Playlists.ShouldBe(
        [
            new ReviewPlacement(older.Id, PlaylistId, 2),
            new ReviewPlacement(newer.Id, Parse("PLsecondPlaylist01"), 5),
        ]);
        reviews[0].Snapshot.ShouldBe(Snapshot("shared-track"));
        reviews[0].FoundAt.ShouldBe(Now.AddSeconds(2));
    }

    [Theory]
    [InlineData(ReviewAnswer.Accept)]
    [InlineData(ReviewAnswer.Reject)]
    public async Task ResolveReviewAsync_AwaitingReview_StoresTheDecisionAndDeletesTheSnapshot(ReviewAnswer answer)
    {
        var link = await AddLinkAsync();
        await AddReviewAsync("v1", link.Id, 3, Now);
        var stored = (await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None)))["v1"];
        stored.TryResolve(answer, Now.AddHours(1), out var resolved).ShouldBeTrue();

        var saved = await UseStoreAsync(store => store.ResolveReviewAsync(resolved, CancellationToken.None));

        saved.ShouldBeTrue();
        (await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None)))["v1"].ShouldBe(resolved);
        (await ScalarAsync<bool>("SELECT resolved_by_owner FROM video_matches WHERE youtube_video_id = 'v1'")).ShouldBeTrue();
        (await CountRowsAsync("review_snapshots")).ShouldBe(0);
        (await UseStoreAsync(store => store.ListReviewsAsync(CancellationToken.None))).ShouldBeEmpty();

        // An accepted video stays the link's to add; a rejected one is no link's any more.
        (await CountRowsAsync("link_review_videos")).ShouldBe(answer == ReviewAnswer.Accept ? 1 : 0);
    }

    [Fact]
    public async Task ResolveReviewAsync_Twice_RefusesTheSecondAndKeepsTheFirstDecision()
    {
        var link = await AddLinkAsync();
        await AddReviewAsync("v1", link.Id, 0, Now);
        var stored = (await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None)))["v1"];
        stored.TryResolve(ReviewAnswer.Reject, Now, out var rejected).ShouldBeTrue();
        stored.TryResolve(ReviewAnswer.Accept, Now, out var accepted).ShouldBeTrue();

        (await UseStoreAsync(store => store.ResolveReviewAsync(rejected, CancellationToken.None))).ShouldBeTrue();
        var second = await UseStoreAsync(store => store.ResolveReviewAsync(accepted, CancellationToken.None));

        second.ShouldBeFalse();
        (await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None)))["v1"].ShouldBe(rejected);
    }

    [Fact]
    public async Task ResolveReviewAsync_SnapshotDeleteFails_RollsBackTheDecision()
    {
        var link = await AddLinkAsync();
        await AddReviewAsync("v1", link.Id, 0, Now);
        var stored = (await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None)))["v1"];
        stored.TryResolve(ReviewAnswer.Accept, Now, out var accepted).ShouldBeTrue();
        await ExecuteAsync(
            """
            CREATE FUNCTION refuse_delete() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'refused'; END $$;
            CREATE TRIGGER refuse_snapshot_delete BEFORE DELETE ON review_snapshots FOR EACH ROW EXECUTE FUNCTION refuse_delete();
            """);

        await Should.ThrowAsync<PostgresException>(() => UseStoreAsync(store => store.ResolveReviewAsync(accepted, CancellationToken.None)));

        (await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None)))["v1"].ShouldBe(stored);
        (await CountRowsAsync("review_snapshots")).ShouldBe(1);
    }

    [Fact]
    public async Task VideoMatchesTable_ResolvedWhileAwaitingReview_IsRejectedByTheDatabase()
    {
        var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            "INSERT INTO video_matches (youtube_video_id, status, matched_at, resolved_by_owner) VALUES ('v1', 'NeedsReview', now(), true)"));

        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
    }

    [Fact]
    public async Task SaveReviewVideosAsync_ReplacesTheLinksReviewVideosAndDeletesSnapshotsNoLinkNeeds()
    {
        var link = await AddLinkAsync();
        await AddReviewAsync("kept", link.Id, 0, Now);
        await AddReviewAsync("removedFromYouTube", link.Id, 1, Now);
        await AddReviewAsync("rejected", link.Id, 2, Now);
        var rejected = (await UseStoreAsync(store => store.GetMatchesAsync(["rejected"], CancellationToken.None)))["rejected"];
        rejected.TryResolve(ReviewAnswer.Reject, Now, out var resolved).ShouldBeTrue();
        await UseStoreAsync(store => store.ResolveReviewAsync(resolved, CancellationToken.None));
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.NotFound("notFound", Now), NoLink, CancellationToken.None));

        // The run read "rejected" as awaiting review before the owner answered.
        await UseStoreAsync(store => store.SaveReviewVideosAsync(
            link.Id, new Dictionary<string, int> { ["kept"] = 7, ["rejected"] = 2, ["notFound"] = 3 }, CancellationToken.None));

        (await ScalarAsync<string>("SELECT string_agg(youtube_video_id || ':' || position, ',') FROM link_review_videos")).ShouldBe("kept:7");
        (await ScalarAsync<string>("SELECT string_agg(youtube_video_id, ',') FROM review_snapshots")).ShouldBe("kept");
        var removed = (await UseStoreAsync(store => store.GetMatchesAsync(["removedFromYouTube"], CancellationToken.None)))["removedFromYouTube"];
        removed.IsSearchedAgain.ShouldBeTrue();
    }

    [Fact]
    public async Task SaveReviewVideosAsync_AcceptedVideo_StaysUntilTheLinkSyncsIt()
    {
        var link = await AddLinkAsync();
        await AddReviewAsync("v1", link.Id, 0, Now);
        var stored = (await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None)))["v1"];
        stored.TryResolve(ReviewAnswer.Accept, Now, out var accepted).ShouldBeTrue();
        await UseStoreAsync(store => store.ResolveReviewAsync(accepted, CancellationToken.None));
        var positions = new Dictionary<string, int> { ["v1"] = 0 };

        await UseStoreAsync(store => store.SaveReviewVideosAsync(link.Id, positions, CancellationToken.None));
        var beforeSync = await CountRowsAsync("link_review_videos");
        await UseStoreAsync(store => store.AddSyncedVideosAsync(link.Id, ["v1"], Now, CancellationToken.None));
        var afterSync = await CountRowsAsync("link_review_videos");
        await UseStoreAsync(store => store.SaveReviewVideosAsync(link.Id, positions, CancellationToken.None));

        beforeSync.ShouldBe(1);
        afterSync.ShouldBe(0);
        (await CountRowsAsync("link_review_videos")).ShouldBe(0);
    }

    [Fact]
    public async Task DeleteLinkAsync_ReviewVideos_DeletesOnlyTheSnapshotsAndAcceptedTrackIdsNoRemainingLinkNeeds()
    {
        var removed = await AddLinkAsync();
        var remaining = PlaylistLink.Create(Parse("PLsecondPlaylist01"), "spotifyPlaylist2", time);
        await UseStoreAsync(store => store.AddLinkAsync(remaining, CancellationToken.None));

        // onlyRemoved / shared: awaiting review. acceptedOnlyRemoved / acceptedShared: accepted, not added by anyone yet.
        await AddReviewAsync("onlyRemoved", removed.Id, 0, Now);
        await AddReviewAsync("shared", removed.Id, 1, Now);
        await AddReviewAsync("acceptedOnlyRemoved", removed.Id, 2, Now);
        await AddReviewAsync("acceptedShared", removed.Id, 3, Now);
        await UseStoreAsync(store => store.SaveReviewVideosAsync(
            remaining.Id, new Dictionary<string, int> { ["shared"] = 0, ["acceptedShared"] = 1 }, CancellationToken.None));
        foreach (var videoId in new[] { "acceptedOnlyRemoved", "acceptedShared" })
        {
            var stored = (await UseStoreAsync(store => store.GetMatchesAsync([videoId], CancellationToken.None)))[videoId];
            stored.TryResolve(ReviewAnswer.Accept, Now, out var accepted).ShouldBeTrue();
            (await UseStoreAsync(store => store.ResolveReviewAsync(accepted, CancellationToken.None))).ShouldBeTrue();
        }

        (await UseStoreAsync(store => store.DeleteLinkAsync(removed.Id, CancellationToken.None))).ShouldBeTrue();

        var left = await UseStoreAsync(store => store.GetMatchesAsync(
            ["onlyRemoved", "shared", "acceptedOnlyRemoved", "acceptedShared"], CancellationToken.None));
        left.Keys.ShouldBe(["onlyRemoved", "shared", "acceptedShared"], ignoreOrder: true);
        left["onlyRemoved"].IsSearchedAgain.ShouldBeTrue();
        left["shared"].AwaitsReview.ShouldBeTrue();
        left["acceptedShared"].SpotifyTrackId.ShouldBe("acceptedShared-track");
        (await ScalarAsync<string>("SELECT string_agg(youtube_video_id, ',') FROM review_snapshots")).ShouldBe("shared");
        (await CountRowsAsync($"link_review_videos WHERE link_id = '{removed.Id}'")).ShouldBe(0);
        var review = (await UseStoreAsync(store => store.ListReviewsAsync(CancellationToken.None))).ShouldHaveSingleItem();
        review.Playlists.ShouldBe([new ReviewPlacement(remaining.Id, Parse("PLsecondPlaylist01"), 0)]);
    }

    [Fact]
    public async Task AddMatchAsync_VideoMatchedBefore_KeepsTheFirstMatch()
    {
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.Matched("v1", "first", Now), NoLink, CancellationToken.None));

        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.NotFound("v1", Now.AddDays(1)), NoLink, CancellationToken.None));

        var loaded = await UseStoreAsync(store => store.GetMatchesAsync(["v1"], CancellationToken.None));
        loaded["v1"].ShouldBe(VideoMatch.Matched("v1", "first", Now));
    }

    [Theory]
    [InlineData("Matched", null)]
    [InlineData("NotFound", "'track'")]
    [InlineData("NeedsReview", "'track'")]
    public async Task VideoMatchesTable_TrackIdThatDoesNotFitTheStatus_IsRejectedByTheDatabase(string status, string? trackId)
    {
        var error = await Should.ThrowAsync<PostgresException>(() => ScalarAsync<object>(
            $"INSERT INTO video_matches (youtube_video_id, status, spotify_track_id, matched_at) " +
            $"VALUES ('v1', '{status}', {trackId ?? "NULL"}, now()) RETURNING youtube_video_id"));

        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
    }

    [Fact]
    public async Task DeleteAllAsync_StoredData_DeletesEveryRow()
    {
        await StoreSyncDataAsync();

        await UseStoreAsync(store => store.DeleteAllAsync(CancellationToken.None));

        (await CountRowsAsync("playlist_links")).ShouldBe(0);
        (await CountRowsAsync("playlist_link_videos")).ShouldBe(0);
        (await CountRowsAsync("video_matches")).ShouldBe(0);
        (await CountRowsAsync("review_snapshots")).ShouldBe(0);
        (await CountRowsAsync("link_review_videos")).ShouldBe(0);
    }

    [Fact]
    public async Task DisconnectAsync_ConnectedWithSyncData_DeletesTheConnectionAndEverySyncRow()
    {
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISpotifyConnectionStore>().SaveAsync(
                SpotifyConnection.Authorize("account", "Owner", "refresh", ["playlist-modify-private"], time),
                CancellationToken.None);
        }

        await StoreSyncDataAsync();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<SpotifyConnectionService>().DisconnectAsync(CancellationToken.None);
        }

        (await CountRowsAsync("spotify_connection")).ShouldBe(0);
        (await CountRowsAsync("playlist_links")).ShouldBe(0);
        (await CountRowsAsync("playlist_link_videos")).ShouldBe(0);
        (await CountRowsAsync("video_matches")).ShouldBe(0);
        (await CountRowsAsync("review_snapshots")).ShouldBe(0);
        (await CountRowsAsync("link_review_videos")).ShouldBe(0);
    }

    [Fact]
    public async Task SaveRetryNotBeforeAsync_SetThenCleared_RoundTrips()
    {
        var link = await AddLinkAsync();
        var retryNotBefore = new DateTimeOffset(2026, 12, 11, 14, 0, 0, TimeSpan.FromHours(2));

        await UseStoreAsync(store => store.SaveRetryNotBeforeAsync(link.Id, retryNotBefore, CancellationToken.None));
        var set = await UseStoreAsync(store => store.GetLinkAsync(link.Id, CancellationToken.None));
        await UseStoreAsync(store => store.SaveRetryNotBeforeAsync(link.Id, null, CancellationToken.None));
        var cleared = await UseStoreAsync(store => store.GetLinkAsync(link.Id, CancellationToken.None));

        set!.RetryNotBefore.ShouldBe(retryNotBefore);
        set.RetryNotBefore!.Value.Offset.ShouldBe(TimeSpan.Zero);
        cleared!.RetryNotBefore.ShouldBeNull();
    }

    [Fact]
    public async Task ListLinksAsync_TwoLinks_ReturnsBothOldestFirst()
    {
        var first = await AddLinkAsync();
        time.Advance(TimeSpan.FromMinutes(1));
        var second = PlaylistLink.Create(Parse("PLsecondPlaylist01"), "spotifyPlaylist2", time);
        await UseStoreAsync(store => store.AddLinkAsync(second, CancellationToken.None));
        await UseStoreAsync(store => store.AddSyncedVideosAsync(second.Id, ["v1"], Now, CancellationToken.None));

        var links = await UseStoreAsync(store => store.ListLinksAsync(CancellationToken.None));

        links.Select(link => link.Id).ShouldBe([first.Id, second.Id]);
        links[1].SyncedVideoIds.ShouldBe(["v1"]);
    }

    [Fact]
    public async Task DeleteLinkAsync_SharedAndUnsharedMatches_DeletesOnlyTrackIdsNoRemainingLinkHasSynced()
    {
        var removed = await AddLinkAsync();
        var remaining = PlaylistLink.Create(Parse("PLsecondPlaylist01"), "spotifyPlaylist2", time);
        await UseStoreAsync(store => store.AddLinkAsync(remaining, CancellationToken.None));

        // only: synced by the removed link alone. shared: synced by both. pending: matched, not synced by anyone yet.
        await UseStoreAsync(store => store.AddSyncedVideosAsync(removed.Id, ["only", "shared", "notFound"], Now, CancellationToken.None));
        await UseStoreAsync(store => store.AddSyncedVideosAsync(remaining.Id, ["shared"], Now, CancellationToken.None));
        VideoMatch[] matches =
        [
            VideoMatch.Matched("only", "fakeTrack0000000000001", Now),
            VideoMatch.Matched("shared", "fakeTrack0000000000002", Now),
            VideoMatch.Matched("pending", "fakeTrack0000000000003", Now),
            VideoMatch.NotFound("notFound", Now),
            VideoMatch.NeedsReview("review", Snapshot("fakeTrack0000000000004"), Now),
        ];
        foreach (var match in matches)
        {
            await UseStoreAsync(store => store.AddMatchAsync(match, new LinkPosition(removed.Id, 0), CancellationToken.None));
        }

        var deleted = await UseStoreAsync(store => store.DeleteLinkAsync(removed.Id, CancellationToken.None));

        deleted.ShouldBeTrue();
        (await UseStoreAsync(store => store.GetLinkAsync(removed.Id, CancellationToken.None))).ShouldBeNull();
        (await CountRowsAsync($"playlist_link_videos WHERE link_id = '{removed.Id}'")).ShouldBe(0);
        (await UseStoreAsync(store => store.GetLinkAsync(remaining.Id, CancellationToken.None)))!.SyncedVideoIds.ShouldBe(["shared"]);
        var left = await UseStoreAsync(store => store.GetMatchesAsync(["only", "shared", "pending", "notFound", "review"], CancellationToken.None));
        left.Keys.ShouldBe(["shared", "notFound", "review"], ignoreOrder: true);

        // The match without a track ID stays; its snapshot, which no remaining link needs, goes.
        left["review"].IsSearchedAgain.ShouldBeTrue();
        (await CountRowsAsync("review_snapshots")).ShouldBe(0);
    }

    [Fact]
    public async Task DeleteLinkAsync_UnknownLink_ReturnsFalseAndDeletesNothing()
    {
        await StoreSyncDataAsync();
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.Matched("unsynced", "fakeTrack0000000000009", Now), NoLink, CancellationToken.None));

        var deleted = await UseStoreAsync(store => store.DeleteLinkAsync(Guid.NewGuid(), CancellationToken.None));

        deleted.ShouldBeFalse();
        (await CountRowsAsync("playlist_links")).ShouldBe(1);
        (await CountRowsAsync("video_matches")).ShouldBe(4);
        (await CountRowsAsync("review_snapshots")).ShouldBe(1);
    }

    private async Task StoreSyncDataAsync()
    {
        var link = await AddLinkAsync();
        await UseStoreAsync(store => store.AddSyncedVideosAsync(link.Id, ["v1"], Now, CancellationToken.None));
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.Matched("v1", "track", Now), NoLink, CancellationToken.None));
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.NotFound("v2", Now), NoLink, CancellationToken.None));
        await AddReviewAsync("v3", link.Id, 2, Now);
        (await CountRowsAsync("playlist_link_videos")).ShouldBe(1);
        (await CountRowsAsync("video_matches")).ShouldBe(3);
        (await CountRowsAsync("review_snapshots")).ShouldBe(1);
        (await CountRowsAsync("link_review_videos")).ShouldBe(1);
    }

    /// <summary>Stores a match awaiting review of a made-up track "{videoId}-track", found by the link at that position.</summary>
    private Task AddReviewAsync(string videoId, Guid linkId, int position, DateTimeOffset foundAt) =>
        UseStoreAsync(store => store.AddMatchAsync(
            VideoMatch.NeedsReview(videoId, Snapshot($"{videoId}-track"), foundAt), new LinkPosition(linkId, position), CancellationToken.None));

    private static ReviewSnapshot Snapshot(string trackId) =>
        new("Fake Artist - Fake Song (Official Video HD)", "Fake Label", new ReviewCandidate(trackId, "Fake Song", ["Fake Artist", "Other Fake"], TimeSpan.FromMilliseconds(201_456)));

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<PlaylistLink> AddLinkAsync()
    {
        var link = PlaylistLink.Create(PlaylistId, "spotifyPlaylist1", time);
        await UseStoreAsync(store => store.AddLinkAsync(link, CancellationToken.None));
        return link;
    }

    private async Task<T> UseStoreAsync<T>(Func<IPlaylistSyncStore, Task<T>> action)
    {
        await using var scope = services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IPlaylistSyncStore>());
    }

    private async Task UseStoreAsync(Func<IPlaylistSyncStore, Task> action) =>
        await UseStoreAsync(async store =>
        {
            await action(store);
            return true;
        });

    private async Task<long> CountRowsAsync(string table) =>
        await ScalarAsync<long>($"SELECT count(*) FROM {table}");

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static YouTubePlaylistId Parse(string id) =>
        YouTubePlaylistId.TryParse(id, out var parsed) ? parsed : throw new InvalidOperationException();
}
