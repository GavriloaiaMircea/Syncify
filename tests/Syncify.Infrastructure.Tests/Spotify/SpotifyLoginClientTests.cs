using System.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Spotify;
using Syncify.Application.Spotify.Login;
using Syncify.Infrastructure.Spotify;

namespace Syncify.Infrastructure.Tests.Spotify;

public sealed class SpotifyLoginClientTests : IDisposable
{
    private readonly SpotifyApiFake api = new();

    public void Dispose() => api.Dispose();

    [Fact]
    public void BuildAuthorizeUri_Always_HasEveryParameterSpotifyNeeds()
    {
        var client = Client();

        var uri = client.BuildAuthorizeUri("the-state", "the-challenge", SpotifyScopes.Requested);

        uri.GetLeftPart(UriPartial.Path).ShouldEndWith("/accounts/authorize");
        var query = HttpUtility.ParseQueryString(uri.Query);
        query.AllKeys.ShouldBe(
            ["response_type", "client_id", "redirect_uri", "state", "code_challenge_method", "code_challenge", "scope"],
            ignoreOrder: true);
        query["response_type"].ShouldBe("code");
        query["client_id"].ShouldBe(SpotifyApiFake.ClientId);
        query["redirect_uri"].ShouldBe(SpotifyApiFake.RedirectUri);
        query["state"].ShouldBe("the-state");
        query["code_challenge_method"].ShouldBe("S256");
        query["code_challenge"].ShouldBe("the-challenge");
        query["scope"].ShouldBe("playlist-read-private playlist-read-collaborative playlist-modify-private playlist-modify-public");
    }

    [Fact]
    public void BuildAuthorizeUri_Scopes_AreSeparatedByAnEncodedSpace()
    {
        var uri = Client().BuildAuthorizeUri("s", "c", ["a", "b"]);

        uri.AbsoluteUri.ShouldContain("scope=a%20b");
    }

    [Fact]
    public void BuildAuthorizeUri_NoClientId_FailsOptionsValidation()
    {
        var client = api.CreateServices(clientId: null).GetRequiredService<ISpotifyLoginClient>();

        Should.Throw<Microsoft.Extensions.Options.OptionsValidationException>(() => client.BuildAuthorizeUri("s", "c", ["a"]));
    }

    [Fact]
    public async Task ExchangeCodeAsync_Always_PostsTheFormWithoutTheClientSecret()
    {
        await Client().ExchangeCodeAsync("the-code", "the-verifier", CancellationToken.None);

        var request = api.RequestsTo(SpotifyApiFake.TokenPath).ShouldHaveSingleItem();
        request.Method.ShouldBe("POST");
        SpotifyApiFake.Header(request, "Content-Type").ShouldStartWith("application/x-www-form-urlencoded");
        SpotifyApiFake.Header(request, "Authorization").ShouldBeNull();
        SpotifyApiFake.FormFields(request).ShouldBe(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = "the-code",
            ["redirect_uri"] = SpotifyApiFake.RedirectUri,
            ["client_id"] = SpotifyApiFake.ClientId,
            ["code_verifier"] = "the-verifier",
        });
        request.Body!.ShouldNotContain(SpotifyApiFake.ClientSecret);
    }

    [Fact]
    public async Task ExchangeCodeAsync_PkcePairFromALogin_SendsTheVerifierWhoseChallengeWasInTheAuthorizeUri()
    {
        var client = Client();
        var verifier = SpotifyPkce.CreateCodeVerifier();
        var uri = client.BuildAuthorizeUri("state", SpotifyPkce.ChallengeFor(verifier), SpotifyScopes.Requested);

        await client.ExchangeCodeAsync("the-code", verifier, CancellationToken.None);

        var sentVerifier = SpotifyApiFake.FormFields(api.RequestsTo(SpotifyApiFake.TokenPath).Single())["code_verifier"];
        SpotifyPkce.ChallengeFor(sentVerifier).ShouldBe(HttpUtility.ParseQueryString(uri.Query)["code_challenge"]);
    }

    [Fact]
    public async Task ExchangeCodeAsync_Success_ReturnsTokensScopesAndExpiry()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));

        var result = await Client(time).ExchangeCodeAsync("the-code", "the-verifier", CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Tokens.AccessToken.ShouldBe(SpotifyApiFake.UserAccessToken);
        result.Tokens.RefreshToken.ShouldBe(SpotifyApiFake.UserRefreshToken);
        result.Tokens.AccessTokenExpiresAt.ShouldBe(time.GetUtcNow().AddHours(1));
        result.Tokens.GrantedScopes.ShouldBe(
            ["playlist-read-private", "playlist-read-collaborative", "playlist-modify-private", "playlist-modify-public"]);
    }

    [Fact]
    public async Task ExchangeCodeAsync_Success_DoesNotLeakTokensThroughToString()
    {
        var result = await Client().ExchangeCodeAsync("the-code", "the-verifier", CancellationToken.None);

        var text = result.ToString();
        text.ShouldNotContain(SpotifyApiFake.UserAccessToken);
        text.ShouldNotContain(SpotifyApiFake.UserRefreshToken);
    }

    [Fact]
    public async Task ExchangeCodeAsync_FewerScopesGranted_ReturnsWhatSpotifyGranted()
    {
        api.RespondToCodeExchangeWithJson(
            """{"access_token":"a","token_type":"Bearer","scope":"playlist-modify-private","expires_in":3600,"refresh_token":"r"}""");

        var result = await Client().ExchangeCodeAsync("the-code", "the-verifier", CancellationToken.None);

        result.Tokens!.GrantedScopes.ShouldBe(["playlist-modify-private"]);
    }

    [Fact]
    public async Task ExchangeCodeAsync_InvalidGrant_ReturnsRejected()
    {
        api.RespondToCodeExchange("Errors/invalid-grant.json", 400);

        var result = await Client().ExchangeCodeAsync("used-code", "the-verifier", CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.Error.ShouldBe("invalid_grant");
    }

    [Fact]
    public async Task ExchangeCodeAsync_InvalidClient_ThrowsBecauseTheConfigurationIsWrong()
    {
        api.RespondToCodeExchange("Errors/invalid-client.json", 400);

        var error = await Should.ThrowAsync<HttpRequestException>(
            () => Client().ExchangeCodeAsync("the-code", "the-verifier", CancellationToken.None));

        error.Message.ShouldContain("invalid_client");
    }

    [Fact]
    public async Task ExchangeCodeAsync_NoRefreshToken_Throws()
    {
        api.RespondToCodeExchangeWithJson("""{"access_token":"a","token_type":"Bearer","expires_in":3600}""");

        await Should.ThrowAsync<InvalidOperationException>(
            () => Client().ExchangeCodeAsync("the-code", "the-verifier", CancellationToken.None));
    }

    [Fact]
    public async Task ExchangeCodeAsync_Always_DoesNotUseTheAppToken()
    {
        await Client().ExchangeCodeAsync("the-code", "the-verifier", CancellationToken.None);

        api.RequestsTo(SpotifyApiFake.TokenPath).ShouldAllBe(request => !request.Body!.Contains("client_credentials"));
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_Always_PostsTheRefreshGrantWithTheClientIdAndNoSecret()
    {
        await Client().RefreshAccessTokenAsync("the-refresh-token", CancellationToken.None);

        var request = api.RequestsTo(SpotifyApiFake.TokenPath).ShouldHaveSingleItem();
        SpotifyApiFake.Header(request, "Content-Type").ShouldStartWith("application/x-www-form-urlencoded");
        SpotifyApiFake.Header(request, "Authorization").ShouldBeNull();
        SpotifyApiFake.FormFields(request).ShouldBe(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = "the-refresh-token",
            ["client_id"] = SpotifyApiFake.ClientId,
        });
        request.Body!.ShouldNotContain(SpotifyApiFake.ClientSecret);
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_RecordedResponseWithoutRotation_ReturnsTheTokenAndNoRefreshToken()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));

        var result = await Client(time).RefreshAccessTokenAsync("the-refresh-token", CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Tokens.AccessToken.ShouldBe(SpotifyApiFake.RefreshedAccessToken);
        result.Tokens.AccessTokenExpiresAt.ShouldBe(time.GetUtcNow().AddHours(1));
        result.Tokens.RefreshToken.ShouldBeNull();
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_ResponseWithANewRefreshToken_ReturnsIt()
    {
        // The documented rotation response: the recorded refresh did not rotate.
        api.RespondToRefreshWithJson(
            """{"access_token":"a","token_type":"Bearer","expires_in":3600,"scope":"playlist-modify-private","refresh_token":"rotated"}""");

        var result = await Client().RefreshAccessTokenAsync("the-refresh-token", CancellationToken.None);

        result.Tokens!.RefreshToken.ShouldBe("rotated");
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_InvalidGrant_ReturnsRejected()
    {
        api.RespondToRefresh("Errors/invalid-grant.json", 400);

        var result = await Client().RefreshAccessTokenAsync("revoked", CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.RefreshTokenRejected.ShouldBeTrue();
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_InvalidClient_ThrowsBecauseTheConfigurationIsWrong()
    {
        api.RespondToRefresh("Errors/invalid-client.json", 400);

        var error = await Should.ThrowAsync<HttpRequestException>(
            () => Client().RefreshAccessTokenAsync("the-refresh-token", CancellationToken.None));

        error.Message.ShouldContain("invalid_client");
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_RateLimited_ReturnsRateLimitedNotRejected()
    {
        api.RateLimitRefresh("0");

        var result = await Client().RefreshAccessTokenAsync("the-refresh-token", CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        result.RefreshTokenRejected.ShouldBeFalse();
        result.RetryAfter.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public async Task RefreshAccessTokenAsync_ServerError_Throws()
    {
        api.RespondToRefreshWithJson("{}", 503);

        var error = await Should.ThrowAsync<HttpRequestException>(
            () => Client().RefreshAccessTokenAsync("the-refresh-token", CancellationToken.None));

        error.StatusCode.ShouldBe(System.Net.HttpStatusCode.ServiceUnavailable);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    public async Task RefreshAccessTokenAsync_ServerError_IsNotSentTwice(int statusCode)
    {
        // A lost response may have rotated the token; a retry would send the old one and get invalid_grant.
        api.RespondToRefreshWithJson("{}", statusCode);

        await Should.ThrowAsync<HttpRequestException>(
            () => Client().RefreshAccessTokenAsync("the-refresh-token", CancellationToken.None));

        api.RequestsTo(SpotifyApiFake.TokenPath).Count.ShouldBe(1);
    }

    [Fact]
    public async Task ExchangeCodeAsync_ServerError_IsNotSentTwiceBecauseTheCodeIsSingleUse()
    {
        api.RespondToCodeExchangeWithJson("{}", 500);

        await Should.ThrowAsync<HttpRequestException>(
            () => Client().ExchangeCodeAsync("the-code", "the-verifier", CancellationToken.None));

        api.RequestsTo(SpotifyApiFake.TokenPath).Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetCurrentUserAsync_RecordedResponse_ReturnsAccountIdAndDisplayName()
    {
        var result = await Client().GetCurrentUserAsync(SpotifyApiFake.UserAccessToken, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Profile.ShouldBe(new SpotifyUserProfile("fakeAccount01", "Fake Owner"));
    }

    [Fact]
    public async Task GetCurrentUserAsync_Always_SendsTheUserTokenAndNeverAsksForAnAppToken()
    {
        await Client().GetCurrentUserAsync("the-user-token", CancellationToken.None);

        var request = api.RequestsTo(SpotifyApiFake.MePath).ShouldHaveSingleItem();
        SpotifyApiFake.Header(request, "Authorization").ShouldBe("Bearer the-user-token");
        api.RequestsTo(SpotifyApiFake.TokenPath).ShouldBeEmpty();
    }

    [Fact]
    public async Task GetCurrentUserAsync_NullDisplayName_ReturnsNull()
    {
        api.RespondToMeWithJson("""{"account_id":"acc","display_name":null,"id":"user"}""");

        var result = await Client().GetCurrentUserAsync("token", CancellationToken.None);

        result.Profile!.DisplayName.ShouldBeNull();
    }

    [Theory]
    [InlineData("""{"display_name":"Owner","id":"user"}""")]
    [InlineData("""{"account_id":"","display_name":"Owner","id":"user"}""")]
    public async Task GetCurrentUserAsync_NoAccountId_ThrowsRatherThanFallingBackToId(string json)
    {
        api.RespondToMeWithJson(json);

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => Client().GetCurrentUserAsync("token", CancellationToken.None));

        error.Message.ShouldContain("account_id");
    }

    [Fact]
    public async Task GetCurrentUserAsync_Unauthorized_Throws()
    {
        api.RespondToMeWithJson("""{"error":{"status":401,"message":"Invalid access token"}}""", 401);

        var error = await Should.ThrowAsync<HttpRequestException>(
            () => Client().GetCurrentUserAsync("token", CancellationToken.None));

        error.StatusCode.ShouldBe(System.Net.HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetCurrentUserAsync_DuringAPauseStartedBySearch_ReturnsRateLimitedWithoutCallingSpotify()
    {
        var time = new FakeTimeProvider();
        var services = api.CreateServices(timeProvider: time);
        api.RateLimitSearches("85992");
        await services.GetRequiredService<ISpotifyClient>().SearchTracksAsync("query", CancellationToken.None);

        var result = await services.GetRequiredService<ISpotifyLoginClient>()
            .GetCurrentUserAsync("token", CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        result.RetryAfter.ShouldBe(TimeSpan.FromSeconds(85992));
        api.RequestsTo(SpotifyApiFake.MePath).ShouldBeEmpty();
    }

    [Fact]
    public async Task GetCurrentUserAsync_RateLimited_PausesTheSharedGateForSearchToo()
    {
        var time = new FakeTimeProvider();
        var services = api.CreateServices(timeProvider: time);
        api.RateLimitMe("85992");
        (await services.GetRequiredService<ISpotifyLoginClient>().GetCurrentUserAsync("token", CancellationToken.None))
            .IsSuccess.ShouldBeFalse();

        var search = await services.GetRequiredService<ISpotifyClient>().SearchTracksAsync("query", CancellationToken.None);

        search.RetryAfter.ShouldBe(TimeSpan.FromSeconds(85992));
        api.RequestsTo(SpotifyApiFake.SearchPath).ShouldBeEmpty();
    }

    [Fact]
    public async Task GetCurrentUserAsync_Always_IsPacedWithSearchRequests()
    {
        var time = new FakeTimeProvider();
        var services = api.CreateServices(timeProvider: time, maxRequestsPerSecond: 1);
        await services.GetRequiredService<ISpotifyClient>().SearchTracksAsync("query", CancellationToken.None);

        var me = services.GetRequiredService<ISpotifyLoginClient>().GetCurrentUserAsync("token", CancellationToken.None);
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        me.IsCompleted.ShouldBeFalse();
        api.RequestsTo(SpotifyApiFake.MePath).ShouldBeEmpty();

        time.Advance(TimeSpan.FromSeconds(1));
        var result = await me.WaitAsync(TimeSpan.FromSeconds(10));

        result.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData("Errors/quota-exceeded.json", 1)]
    [InlineData("Errors/rate-limited.json", 4)]
    public async Task GetCurrentUserAsync_RateLimited_RetriesOnlyWithoutQuotaReason(string fixture, int expectedRequests)
    {
        api.RateLimitMe("0", fixture);

        var result = await Client().GetCurrentUserAsync("token", CancellationToken.None);

        result.IsSuccess.ShouldBeFalse();
        api.RequestsTo(SpotifyApiFake.MePath).Count.ShouldBe(expectedRequests);
    }

    [Fact]
    public async Task GetCurrentUserAsync_RateLimitedOnce_RetriesAndSucceeds()
    {
        api.RateLimitFirstMe("0");

        var result = await Client().GetCurrentUserAsync("token", CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        api.RequestsTo(SpotifyApiFake.MePath).Count.ShouldBe(2);
    }

    private ISpotifyLoginClient Client(TimeProvider? time = null) =>
        api.CreateServices(timeProvider: time).GetRequiredService<ISpotifyLoginClient>();
}
