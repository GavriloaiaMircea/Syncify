using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Sync;
using Syncify.Application.Tests.Fakes;
using Syncify.Domain.Spotify;
using Syncify.Domain.Sync;

namespace Syncify.Application.Tests.Spotify.Login;

public sealed class SpotifyConnectionServiceTests
{
    private static readonly DateTimeOffset AuthorizedAt = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(AuthorizedAt);
    private readonly FakeSpotifyConnectionStore store = new();
    private readonly FakePlaylistSyncStore syncStore = new();
    private readonly SyncLeases leases = new();
    private readonly SyncQueue queue = new();
    private readonly SpotifyUserAccessToken accessToken;

    public SpotifyConnectionServiceTests() => accessToken = new SpotifyUserAccessToken(time);

    [Fact]
    public async Task GetStatusAsync_NothingConnected_ReturnsNotConnected()
    {
        var status = await Service().GetStatusAsync(CancellationToken.None);

        status.ShouldBe(new SpotifyConnectionStatus(false, null, null, null, false));
    }

    [Fact]
    public async Task GetStatusAsync_Connected_ReturnsTheConnectionsDates()
    {
        store.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", [], time);

        var status = await Service().GetStatusAsync(CancellationToken.None);

        status.ShouldBe(new SpotifyConnectionStatus(true, "Owner", AuthorizedAt, AuthorizedAt.AddDays(180), false));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(165, false)]
    [InlineData(166, true)]
    [InlineData(179, true)]
    [InlineData(200, true)]
    public async Task GetStatusAsync_DaysAfterLogin_SaysReconnectSoonInTheLastFourteenDays(int days, bool expected)
    {
        store.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", [], time);
        time.Advance(TimeSpan.FromDays(days));

        var status = await Service().GetStatusAsync(CancellationToken.None);

        status.ReconnectSoon.ShouldBe(expected);
    }

    [Fact]
    public async Task GetStatusAsync_StoredTokenCannotBeDecrypted_ForgetsTheConnectionAndReturnsNotConnected()
    {
        store.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", [], time);
        store.ReadError = new CryptographicException("The key was not found in the key ring.");
        accessToken.Set("access", AuthorizedAt.AddHours(1));

        var status = await Service().GetStatusAsync(CancellationToken.None);

        status.ShouldBe(SpotifyConnectionStatus.NotConnected);
        store.Deletes.ShouldBe(1);
        store.Connection.ShouldBeNull();
        accessToken.Current.ShouldBeNull();
    }

    [Fact]
    public async Task GetStatusAsync_StoreFailsOtherwise_Throws()
    {
        store.ReadError = new InvalidOperationException("database down");

        await Should.ThrowAsync<InvalidOperationException>(() => Service().GetStatusAsync(CancellationToken.None));

        store.Deletes.ShouldBe(0);
    }

    [Fact]
    public async Task DisconnectAsync_Connected_DeletesTheConnectionAndForgetsTheAccessToken()
    {
        store.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", [], time);
        accessToken.Set("access", AuthorizedAt.AddHours(1));

        await Service().DisconnectAsync(CancellationToken.None);

        store.Connection.ShouldBeNull();
        accessToken.Current.ShouldBeNull();
    }

    [Fact]
    public async Task DisconnectAsync_NothingConnected_DoesNothing()
    {
        await Should.NotThrowAsync(() => Service().DisconnectAsync(CancellationToken.None));
    }

    [Fact]
    public async Task DisconnectAsync_WithSyncData_DeletesEveryLinkSyncedVideoAndMatch()
    {
        store.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", [], time);
        var link = PlaylistLink.Create(FakeYouTubeClient.PlaylistId, "spotifyPlaylist", time);
        await syncStore.AddLinkAsync(link, CancellationToken.None);
        await syncStore.AddSyncedVideosAsync(link.Id, ["video1"], AuthorizedAt, CancellationToken.None);
        await syncStore.AddMatchAsync(VideoMatch.Matched("video1", "track1", AuthorizedAt), new LinkPosition(link.Id, 0), CancellationToken.None);

        await Service().DisconnectAsync(CancellationToken.None);

        syncStore.DeleteAllCalls.ShouldBe(1);
        syncStore.Links.ShouldBeEmpty();
        syncStore.SyncedVideos.ShouldBeEmpty();
        syncStore.Matches.ShouldBeEmpty();
        store.Connection.ShouldBeNull();
    }

    [Fact]
    public async Task DisconnectAsync_SyncRunning_StopsItBeforeDeletingAndRefusesNewOnesMeanwhile()
    {
        store.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", [], time);
        var running = leases.TryAcquire(SyncLeases.SyncKey(Guid.NewGuid()), CancellationToken.None).Lease!;
        SyncLeaseRefusal? refusalDuringDelete = null;
        syncStore.BeforeDeleteAll = () =>
            refusalDuringDelete = leases.TryAcquire(SyncLeases.SyncKey(Guid.NewGuid()), CancellationToken.None).Refusal;

        var disconnect = Service().DisconnectAsync(CancellationToken.None);

        running.WasStopped.ShouldBeTrue();

        // Only the running sync letting go of its lease can let the disconnect go on, so these hold without waiting.
        disconnect.IsCompleted.ShouldBeFalse();
        syncStore.DeleteAllCalls.ShouldBe(0);
        store.Connection.ShouldNotBeNull();

        running.Dispose();
        await disconnect.WaitAsync(TimeSpan.FromSeconds(5));

        syncStore.DeleteAllCalls.ShouldBe(1);
        store.Connection.ShouldBeNull();
        refusalDuringDelete.ShouldBe(SyncLeaseRefusal.Blocked);
        using var afterwards = leases.TryAcquire("next", CancellationToken.None).Lease;
        afterwards.ShouldNotBeNull();
    }

    [Fact]
    public async Task DisconnectAsync_SyncsQueued_DropsThem()
    {
        store.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", [], time);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        queue.TryEnqueue(first);
        queue.TryEnqueue(second);

        await Service().DisconnectAsync(CancellationToken.None);

        queue.GetState(first).ShouldBe(SyncJobState.Idle);
        queue.GetState(second).ShouldBe(SyncJobState.Idle);
    }

    [Fact]
    public async Task GetStatusAsync_StoredTokenCannotBeDecrypted_KeepsTheSyncData()
    {
        store.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", [], time);
        store.ReadError = new CryptographicException("The key was not found in the key ring.");
        await syncStore.AddMatchAsync(VideoMatch.NotFound("video1", AuthorizedAt), new LinkPosition(Guid.NewGuid(), 0), CancellationToken.None);

        await Service().GetStatusAsync(CancellationToken.None);

        syncStore.DeleteAllCalls.ShouldBe(0);
        syncStore.Matches.Count.ShouldBe(1);
    }

    private SpotifyConnectionService Service() =>
        new(new SpotifyStoredConnection(store, accessToken, NullLogger<SpotifyStoredConnection>.Instance), syncStore, leases, queue, time);
}
