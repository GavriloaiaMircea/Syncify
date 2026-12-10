using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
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
    public async Task AddMatchAsync_EveryStatus_RoundTrips()
    {
        VideoMatch[] matches =
        [
            VideoMatch.Matched("v1", "fakeTrack0000000000001", Now),
            VideoMatch.NeedsReview("v2", Now),
            VideoMatch.NotFound("v3", Now),
        ];
        foreach (var match in matches)
        {
            await UseStoreAsync(store => store.AddMatchAsync(match, CancellationToken.None));
        }

        var loaded = await UseStoreAsync(store => store.GetMatchesAsync(["v1", "v2", "v3", "v4"], CancellationToken.None));

        loaded.Values.ShouldBe(matches, ignoreOrder: true);
        loaded.Keys.ShouldNotContain("v4");
    }

    [Fact]
    public async Task AddMatchAsync_VideoMatchedBefore_KeepsTheFirstMatch()
    {
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.Matched("v1", "first", Now), CancellationToken.None));

        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.NotFound("v1", Now.AddDays(1)), CancellationToken.None));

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
        await UseStoreAsync(store => store.AddSyncedVideosAsync(removed.Id, ["only", "shared", "notFound", "review"], Now, CancellationToken.None));
        await UseStoreAsync(store => store.AddSyncedVideosAsync(remaining.Id, ["shared"], Now, CancellationToken.None));
        VideoMatch[] matches =
        [
            VideoMatch.Matched("only", "fakeTrack0000000000001", Now),
            VideoMatch.Matched("shared", "fakeTrack0000000000002", Now),
            VideoMatch.Matched("pending", "fakeTrack0000000000003", Now),
            VideoMatch.NotFound("notFound", Now),
            VideoMatch.NeedsReview("review", Now),
        ];
        foreach (var match in matches)
        {
            await UseStoreAsync(store => store.AddMatchAsync(match, CancellationToken.None));
        }

        var deleted = await UseStoreAsync(store => store.DeleteLinkAsync(removed.Id, CancellationToken.None));

        deleted.ShouldBeTrue();
        (await UseStoreAsync(store => store.GetLinkAsync(removed.Id, CancellationToken.None))).ShouldBeNull();
        (await CountRowsAsync($"playlist_link_videos WHERE link_id = '{removed.Id}'")).ShouldBe(0);
        (await UseStoreAsync(store => store.GetLinkAsync(remaining.Id, CancellationToken.None)))!.SyncedVideoIds.ShouldBe(["shared"]);
        var left = await UseStoreAsync(store => store.GetMatchesAsync(["only", "shared", "pending", "notFound", "review"], CancellationToken.None));
        left.Keys.ShouldBe(["shared", "notFound", "review"], ignoreOrder: true);
    }

    [Fact]
    public async Task DeleteLinkAsync_UnknownLink_ReturnsFalseAndDeletesNothing()
    {
        await StoreSyncDataAsync();
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.Matched("unsynced", "fakeTrack0000000000009", Now), CancellationToken.None));

        var deleted = await UseStoreAsync(store => store.DeleteLinkAsync(Guid.NewGuid(), CancellationToken.None));

        deleted.ShouldBeFalse();
        (await CountRowsAsync("playlist_links")).ShouldBe(1);
        (await CountRowsAsync("video_matches")).ShouldBe(3);
    }

    private async Task StoreSyncDataAsync()
    {
        var link = await AddLinkAsync();
        await UseStoreAsync(store => store.AddSyncedVideosAsync(link.Id, ["v1"], Now, CancellationToken.None));
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.Matched("v1", "track", Now), CancellationToken.None));
        await UseStoreAsync(store => store.AddMatchAsync(VideoMatch.NotFound("v2", Now), CancellationToken.None));
        (await CountRowsAsync("playlist_link_videos")).ShouldBe(1);
        (await CountRowsAsync("video_matches")).ShouldBe(2);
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
