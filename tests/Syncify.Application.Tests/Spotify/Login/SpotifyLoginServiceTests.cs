using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Tests.Fakes;

namespace Syncify.Application.Tests.Spotify.Login;

public sealed class SpotifyLoginServiceTests
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeSpotifyLoginClient spotify = new();
    private readonly FakeSpotifyConnectionStore store = new();
    private readonly SpotifyUserAccessToken accessToken;
    private readonly PendingSpotifyLogins pending;
    private readonly SpotifyLoginService service;

    public SpotifyLoginServiceTests()
    {
        pending = new PendingSpotifyLogins(time);
        accessToken = new SpotifyUserAccessToken(time);
        service = new SpotifyLoginService(spotify, pending, store, accessToken, time);
    }

    [Fact]
    public void StartLogin_Always_AsksForTheRequestedScopesWithAPendingStateAndS256Challenge()
    {
        var uri = service.StartLogin();

        var request = spotify.AuthorizeRequest.ShouldNotBeNull();
        uri.Query.ShouldBe($"?state={request.State}");
        request.Scopes.ShouldBe(
            ["playlist-read-private", "playlist-read-collaborative", "playlist-modify-private", "playlist-modify-public"]);
        pending.TryTake(request.State, out var verifier).ShouldBeTrue();
        SpotifyPkce.ChallengeFor(verifier).ShouldBe(request.CodeChallenge);
    }

    [Fact]
    public void StartLogin_TwoLogins_UseDifferentStates()
    {
        service.StartLogin();
        var first = spotify.AuthorizeRequest!.Value.State;
        service.StartLogin();

        spotify.AuthorizeRequest!.Value.State.ShouldNotBe(first);
    }

    [Fact]
    public async Task CompleteLoginAsync_ValidCallback_ExchangesWithTheLoginsVerifierAndSavesTheConnection()
    {
        var state = StartLogin(out var challenge);

        var outcome = await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.Connected);
        var (code, verifier) = spotify.Exchanges.ShouldHaveSingleItem();
        code.ShouldBe("the-code");
        SpotifyPkce.ChallengeFor(verifier).ShouldBe(challenge);
        spotify.ProfileRequests.ShouldBe([FakeSpotifyLoginClient.AccessToken]);

        var connection = store.Connection.ShouldNotBeNull();
        connection.AccountId.ShouldBe("fake-account-id");
        connection.DisplayName.ShouldBe("Fake Owner");
        connection.RefreshToken.ShouldBe(FakeSpotifyLoginClient.RefreshToken);
        connection.Scopes.ShouldBe(["playlist-modify-private", "playlist-read-private"]);
        connection.AuthorizedAt.ShouldBe(time.GetUtcNow());
    }

    [Fact]
    public async Task CompleteLoginAsync_ValidCallback_KeepsTheAccessTokenInMemory()
    {
        var state = StartLogin(out _);

        await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        accessToken.Current.ShouldBe((FakeSpotifyLoginClient.AccessToken, spotify.ExchangeResult.Tokens!.AccessTokenExpiresAt));
    }

    [Fact]
    public async Task CompleteLoginAsync_ProfileWithoutDisplayName_SavesNullDisplayName()
    {
        spotify.ProfileResult = SpotifyUserProfileResult.Success(new SpotifyUserProfile("fake-account-id", null));
        var state = StartLogin(out _);

        await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        store.Connection.ShouldNotBeNull().DisplayName.ShouldBeNull();
    }

    [Fact]
    public async Task CompleteLoginAsync_AccessDenied_ReturnsDeniedWithoutCallingSpotify()
    {
        var state = StartLogin(out _);

        var outcome = await service.CompleteLoginAsync(null, state, "access_denied", CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.Denied);
        ShouldHaveChangedNothing();
    }

    [Fact]
    public async Task CompleteLoginAsync_AccessDenied_UsesUpTheState()
    {
        var state = StartLogin(out _);
        await service.CompleteLoginAsync(null, state, "access_denied", CancellationToken.None);

        var outcome = await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.InvalidState);
        ShouldHaveChangedNothing();
    }

    [Theory]
    [InlineData("access_denied")]
    [InlineData(null)]
    public async Task CompleteLoginAsync_UnknownState_ReturnsInvalidStateWithoutCallingSpotify(string? error)
    {
        StartLogin(out _);

        var outcome = await service.CompleteLoginAsync("the-code", "forged-state", error, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.InvalidState);
        ShouldHaveChangedNothing();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task CompleteLoginAsync_NoState_ReturnsInvalidState(string? state)
    {
        StartLogin(out _);

        var outcome = await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.InvalidState);
        ShouldHaveChangedNothing();
    }

    [Fact]
    public async Task CompleteLoginAsync_ExpiredState_ReturnsInvalidState()
    {
        var state = StartLogin(out _);
        time.Advance(TimeSpan.FromMinutes(10));

        var outcome = await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.InvalidState);
        ShouldHaveChangedNothing();
    }

    [Fact]
    public async Task CompleteLoginAsync_ReusedState_ReturnsInvalidStateTheSecondTime()
    {
        var state = StartLogin(out _);
        (await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None)).ShouldBe(SpotifyLoginOutcome.Connected);

        var outcome = await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.InvalidState);
        spotify.Exchanges.Count.ShouldBe(1);
        store.Saves.ShouldBe(1);
    }

    [Theory]
    [InlineData(null, "server_error")]
    [InlineData(null, "invalid_scope")]
    [InlineData(null, null)]
    [InlineData("", null)]
    public async Task CompleteLoginAsync_NoCodeOrOtherError_ReturnsAuthorizationFailed(string? code, string? error)
    {
        var state = StartLogin(out _);

        var outcome = await service.CompleteLoginAsync(code, state, error, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.AuthorizationFailed);
        ShouldHaveChangedNothing();
    }

    [Fact]
    public async Task CompleteLoginAsync_CodeRejected_ReturnsCodeRejectedAndSavesNothing()
    {
        spotify.ExchangeResult = SpotifyCodeExchangeResult.Rejected("invalid_grant");
        var state = StartLogin(out _);

        var outcome = await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.CodeRejected);
        spotify.ProfileRequests.ShouldBeEmpty();
        store.Saves.ShouldBe(0);
        accessToken.Current.ShouldBeNull();
    }

    [Fact]
    public async Task CompleteLoginAsync_ProfileRateLimited_ReturnsRateLimitedAndSavesNothing()
    {
        spotify.ProfileResult = SpotifyUserProfileResult.RateLimited(TimeSpan.FromHours(1));
        var state = StartLogin(out _);

        var outcome = await service.CompleteLoginAsync("the-code", state, null, CancellationToken.None);

        outcome.ShouldBe(SpotifyLoginOutcome.RateLimited);
        store.Saves.ShouldBe(0);
        accessToken.Current.ShouldBeNull();
    }

    private string StartLogin(out string codeChallenge)
    {
        service.StartLogin();
        var request = spotify.AuthorizeRequest!.Value;
        codeChallenge = request.CodeChallenge;
        return request.State;
    }

    private void ShouldHaveChangedNothing()
    {
        spotify.Exchanges.ShouldBeEmpty();
        spotify.ProfileRequests.ShouldBeEmpty();
        store.Saves.ShouldBe(0);
        accessToken.Current.ShouldBeNull();
    }
}
