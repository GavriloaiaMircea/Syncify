using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Tests.Fakes;
using Syncify.Domain.Spotify;

namespace Syncify.Application.Tests.Spotify.Login;

public sealed class SpotifyConnectionServiceTests
{
    private static readonly DateTimeOffset AuthorizedAt = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(AuthorizedAt);
    private readonly FakeSpotifyConnectionStore store = new();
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

    private SpotifyConnectionService Service() =>
        new(new SpotifyStoredConnection(store, accessToken, NullLogger<SpotifyStoredConnection>.Instance), time);
}
