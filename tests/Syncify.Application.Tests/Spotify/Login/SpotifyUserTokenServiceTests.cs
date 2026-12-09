using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Tests.Fakes;
using Syncify.Domain.Spotify;

namespace Syncify.Application.Tests.Spotify.Login;

public sealed class SpotifyUserTokenServiceTests : IDisposable
{
    private static readonly DateTimeOffset AuthorizedAt = new(2026, 11, 1, 9, 30, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(Now);
    private readonly FakeSpotifyLoginClient spotify = new();
    private readonly FakeSpotifyConnectionStore store = new();
    private readonly SpotifyUserAccessToken accessToken;

    public SpotifyUserTokenServiceTests() => accessToken = new SpotifyUserAccessToken(time);

    public void Dispose() => accessToken.Dispose();

    [Fact]
    public async Task GetAccessTokenAsync_NothingConnected_ReturnsNotConnectedWithoutAskingSpotify()
    {
        var result = await Service().GetAccessTokenAsync(CancellationToken.None);

        result.Status.ShouldBe(SpotifyAccessTokenStatus.NotConnected);
        spotify.RefreshCount.ShouldBe(0);
    }

    [Fact]
    public async Task GetAccessTokenAsync_NoTokenInMemory_RefreshesWithTheStoredRefreshTokenAndKeepsTheResult()
    {
        Connect();

        var result = await Service().GetAccessTokenAsync(CancellationToken.None);

        result.Status.ShouldBe(SpotifyAccessTokenStatus.Success);
        result.AccessToken.ShouldBe(FakeSpotifyLoginClient.RefreshedAccessToken);
        spotify.LastRefreshToken.ShouldBe("stored-refresh-token");
        accessToken.Current.ShouldBe((FakeSpotifyLoginClient.RefreshedAccessToken, FakeSpotifyLoginClient.RefreshedAccessTokenExpiresAt));
    }

    [Fact]
    public async Task GetAccessTokenAsync_ValidTokenInMemory_ReturnsItWithoutRefreshing()
    {
        Connect();
        accessToken.Set("cached-token", Now.AddMinutes(30));

        var result = await Service().GetAccessTokenAsync(CancellationToken.None);

        result.AccessToken.ShouldBe("cached-token");
        spotify.RefreshCount.ShouldBe(0);
    }

    [Fact]
    public async Task GetAccessTokenAsync_SecondCallAfterARefresh_ReusesTheRefreshedToken()
    {
        Connect();
        await Service().GetAccessTokenAsync(CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(58));

        var result = await Service().GetAccessTokenAsync(CancellationToken.None);

        result.AccessToken.ShouldBe(FakeSpotifyLoginClient.RefreshedAccessToken);
        spotify.RefreshCount.ShouldBe(1);
    }

    [Fact]
    public async Task GetAccessTokenAsync_TokenAboutToExpire_RefreshesIt()
    {
        Connect();
        accessToken.Set("old-token", Now.AddSeconds(30));

        var result = await Service().GetAccessTokenAsync(CancellationToken.None);

        result.AccessToken.ShouldBe(FakeSpotifyLoginClient.RefreshedAccessToken);
        spotify.RefreshCount.ShouldBe(1);
    }

    [Fact]
    public async Task GetAccessTokenAsync_ConcurrentCallers_RefreshOnceAndAllGetTheNewToken()
    {
        Connect();
        spotify.RefreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // One service per caller, like one DI scope per request; they share the singleton.
        var callers = Enumerable.Range(0, 5).Select(_ => Service().GetAccessTokenAsync(CancellationToken.None)).ToList();
        await WaitUntilAsync(() => spotify.RefreshCount == 1);
        callers.ShouldAllBe(caller => !caller.IsCompleted);

        spotify.RefreshGate.SetResult();
        var results = await Task.WhenAll(callers).WaitAsync(TimeSpan.FromSeconds(10));

        results.ShouldAllBe(result => result.AccessToken == FakeSpotifyLoginClient.RefreshedAccessToken);
        spotify.RefreshCount.ShouldBe(1);
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshTokenRotated_SavesTheNewOneAndKeepsAuthorizedAt()
    {
        Connect();
        spotify.RefreshResult = SpotifyTokenRefreshResult.Success(
            new SpotifyRefreshedTokens("access", Now.AddHours(1), "rotated-refresh-token"));

        await Service().GetAccessTokenAsync(CancellationToken.None);

        store.SavedRefreshTokens.ShouldBe(["rotated-refresh-token"]);
        store.Connection.ShouldNotBeNull();
        store.Connection.RefreshToken.ShouldBe("rotated-refresh-token");
        store.Connection.AuthorizedAt.ShouldBe(AuthorizedAt);
        store.Connection.RefreshTokenExpiresAt.ShouldBe(AuthorizedAt.AddDays(180));
    }

    [Fact]
    public async Task GetAccessTokenAsync_NoNewRefreshToken_SavesNothing()
    {
        Connect();

        await Service().GetAccessTokenAsync(CancellationToken.None);

        store.Saves.ShouldBe(0);
    }

    [Fact]
    public async Task GetAccessTokenAsync_CallerGivesUpDuringTheRefresh_RotatedTokenIsStillSaved()
    {
        Connect();
        spotify.RefreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        spotify.RefreshResult = SpotifyTokenRefreshResult.Success(
            new SpotifyRefreshedTokens("access", Now.AddHours(1), "rotated-refresh-token"));
        using var caller = new CancellationTokenSource();

        var request = Service().GetAccessTokenAsync(caller.Token);
        await WaitUntilAsync(() => spotify.RefreshCount == 1);
        await caller.CancelAsync();
        spotify.RefreshGate.SetResult();
        await request.WaitAsync(TimeSpan.FromSeconds(10));

        store.SavedRefreshTokens.ShouldBe(["rotated-refresh-token"]);
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshTokenRejected_DeletesTheConnectionAndReturnsReconnectRequired()
    {
        Connect();
        accessToken.Set("expired-token", Now.AddMinutes(-5));
        spotify.RefreshResult = SpotifyTokenRefreshResult.Rejected();

        var result = await Service().GetAccessTokenAsync(CancellationToken.None);

        result.Status.ShouldBe(SpotifyAccessTokenStatus.ReconnectRequired);
        store.Connection.ShouldBeNull();
        store.Deletes.ShouldBe(1);
        accessToken.Current.ShouldBeNull();
    }

    [Fact]
    public async Task GetAccessTokenAsync_StoredTokenCannotBeDecrypted_DeletesTheConnectionAndReturnsReconnectRequired()
    {
        Connect();
        store.ReadError = new CryptographicException("The key was not found in the key ring.");

        var result = await Service().GetAccessTokenAsync(CancellationToken.None);

        result.Status.ShouldBe(SpotifyAccessTokenStatus.ReconnectRequired);
        store.Deletes.ShouldBe(1);
        spotify.RefreshCount.ShouldBe(0);
        (await Service().GetAccessTokenAsync(CancellationToken.None)).Status.ShouldBe(SpotifyAccessTokenStatus.NotConnected);
    }

    [Fact]
    public async Task GetAccessTokenAsync_StoreFailsOtherwise_Throws()
    {
        store.ReadError = new InvalidOperationException("database down");

        await Should.ThrowAsync<InvalidOperationException>(() => Service().GetAccessTokenAsync(CancellationToken.None));

        store.Deletes.ShouldBe(0);
    }

    [Fact]
    public async Task GetAccessTokenAsync_RateLimited_KeepsTheConnectionAndReturnsTheWait()
    {
        Connect();
        spotify.RefreshResult = SpotifyTokenRefreshResult.RateLimited(TimeSpan.FromSeconds(42));

        var result = await Service().GetAccessTokenAsync(CancellationToken.None);

        result.Status.ShouldBe(SpotifyAccessTokenStatus.RateLimited);
        result.RetryAfter.ShouldBe(TimeSpan.FromSeconds(42));
        store.Connection.ShouldNotBeNull();
        store.Deletes.ShouldBe(0);
    }

    [Fact]
    public async Task Invalidate_RejectedToken_MakesTheNextCallRefresh()
    {
        Connect();
        accessToken.Set("rejected-token", Now.AddMinutes(30));
        var service = Service();

        service.Invalidate("rejected-token");
        var result = await service.GetAccessTokenAsync(CancellationToken.None);

        result.AccessToken.ShouldBe(FakeSpotifyLoginClient.RefreshedAccessToken);
        spotify.RefreshCount.ShouldBe(1);
    }

    private void Connect() => store.Connection = SpotifyConnection.Restore(
        "account", "Owner", "stored-refresh-token", ["playlist-modify-private"], AuthorizedAt);

    private SpotifyUserTokenService Service() =>
        new(new SpotifyStoredConnection(store, accessToken, NullLogger<SpotifyStoredConnection>.Instance),
            store, spotify, accessToken, NullLogger<SpotifyUserTokenService>.Instance);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "timed out waiting");
            await Task.Delay(10);
        }
    }
}
