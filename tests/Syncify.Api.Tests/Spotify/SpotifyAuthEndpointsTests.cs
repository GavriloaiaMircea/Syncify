using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Syncify.TestSupport;

namespace Syncify.Api.Tests.Spotify;

[Collection(PostgresCollection.Name)]
public sealed class SpotifyAuthEndpointsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly SpotifyFake spotify = new();
    private SyncifyApiFactory factory = null!;
    private HttpClient browser = null!;

    public async Task InitializeAsync()
    {
        factory = new SyncifyApiFactory(await postgres.CreateDatabaseAsync(), spotify.Url);
        browser = factory.CreateBrowser();
    }

    public async Task DisposeAsync()
    {
        browser.Dispose();
        await factory.DisposeAsync();
        spotify.Dispose();
    }

    [Fact]
    public async Task Login_Always_RedirectsToSpotifyWithPkceAndTheRequestedScopes()
    {
        using var response = await browser.GetAsync("/auth/spotify/login");

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var location = response.Headers.Location.ShouldNotBeNull();
        location.GetLeftPart(UriPartial.Path).ShouldBe($"{spotify.Url}/accounts/authorize");
        var query = HttpUtility.ParseQueryString(location.Query);
        query["response_type"].ShouldBe("code");
        query["client_id"].ShouldBe(SpotifyFake.ClientId);
        query["redirect_uri"].ShouldBe("http://127.0.0.1:5050/auth/spotify/callback");
        query["code_challenge_method"].ShouldBe("S256");
        query["code_challenge"].ShouldNotBeNullOrWhiteSpace();
        query["state"].ShouldNotBeNullOrWhiteSpace();
        query["scope"].ShouldBe("playlist-read-private playlist-read-collaborative playlist-modify-private playlist-modify-public");
    }

    [Fact]
    public async Task Callback_ValidCodeAndState_ConnectsAndRedirectsToTheDashboard()
    {
        var state = await StartLoginAsync();

        using var response = await browser.GetAsync($"/auth/spotify/callback?code=the-code&state={state}");

        ShouldRedirectToDashboard(response, "connected");
        var status = await GetStatusAsync();
        status.GetProperty("connected").GetBoolean().ShouldBeTrue();
        status.GetProperty("displayName").GetString().ShouldBe("Fake Owner");
    }

    [Fact]
    public async Task Callback_BrowserAbandonsTheRequestDuringTheCodeExchange_StillCompletesTheLogin()
    {
        var watcher = new RequestAbortWatcher("/auth/spotify/callback");
        await using var watched = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter>(watcher)));
        using var watchedBrowser = watched.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var (exchangeArrived, releaseExchange) = spotify.HoldCodeExchanges();
        using var startLogin = await watchedBrowser.GetAsync("/auth/spotify/login");
        var state = HttpUtility.ParseQueryString(startLogin.Headers.Location!.Query)["state"];

        using var abandon = new CancellationTokenSource();
        var callback = watchedBrowser.GetAsync($"/auth/spotify/callback?code=the-code&state={state}", abandon.Token);
        await exchangeArrived.WaitAsync(TimeSpan.FromSeconds(10));
        await abandon.CancelAsync();
        await watcher.Aborted.WaitAsync(TimeSpan.FromSeconds(10));
        releaseExchange();

        // How the abandoned client call ends is up to TestServer; the server-side abort above is what matters.
        await Should.ThrowAsync<OperationCanceledException>(() => callback.WaitAsync(TimeSpan.FromSeconds(10)));

        // The server finishes on its own after the browser has gone; nothing reports back but the stored connection.
        var connected = false;
        for (var deadline = DateTime.UtcNow.AddSeconds(10); !connected && DateTime.UtcNow < deadline; await Task.Delay(50))
        {
            var status = await watchedBrowser.GetFromJsonAsync<JsonElement>("/auth/spotify/status");
            connected = status.GetProperty("connected").GetBoolean();
        }

        connected.ShouldBeTrue();
        spotify.RequestCount(SpotifyFake.MePath).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_AccessDenied_RedirectsWithDeniedAndConnectsNothing()
    {
        var state = await StartLoginAsync();

        using var response = await browser.GetAsync(
            $"/auth/spotify/callback?error=access_denied&state={state}");

        ShouldRedirectToDashboard(response, "denied");
        spotify.RequestCount(SpotifyFake.TokenPath).ShouldBe(0);
        (await GetStatusAsync()).GetProperty("connected").GetBoolean().ShouldBeFalse();
    }

    [Theory]
    [InlineData("/auth/spotify/callback?code=the-code&state=forged")]
    [InlineData("/auth/spotify/callback?code=the-code")]
    [InlineData("/auth/spotify/callback")]
    public async Task Callback_UnknownOrMissingState_RedirectsWithErrorWithoutCallingSpotify(string path)
    {
        await StartLoginAsync();

        using var response = await browser.GetAsync(path);

        ShouldRedirectToDashboard(response, "error");
        spotify.RequestCount(SpotifyFake.TokenPath).ShouldBe(0);
    }

    [Fact]
    public async Task Callback_ReusedState_RedirectsWithErrorTheSecondTime()
    {
        var state = await StartLoginAsync();
        using var first = await browser.GetAsync($"/auth/spotify/callback?code=the-code&state={state}");
        ShouldRedirectToDashboard(first, "connected");

        using var second = await browser.GetAsync($"/auth/spotify/callback?code=the-code&state={state}");

        ShouldRedirectToDashboard(second, "error");
        spotify.RequestCount(SpotifyFake.TokenPath).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_CodeRejectedBySpotify_RedirectsWithError()
    {
        spotify.RejectCodes();
        var state = await StartLoginAsync();

        using var response = await browser.GetAsync($"/auth/spotify/callback?code=used-code&state={state}");

        ShouldRedirectToDashboard(response, "error");
        (await GetStatusAsync()).GetProperty("connected").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Status_NothingConnected_ReturnsNotConnected()
    {
        using var response = await browser.GetAsync("/auth/spotify/status");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var status = await response.Content.ReadFromJsonAsync<JsonElement>();
        status.GetProperty("connected").GetBoolean().ShouldBeFalse();
        status.GetProperty("displayName").ValueKind.ShouldBe(JsonValueKind.Null);
        status.GetProperty("authorizedAt").ValueKind.ShouldBe(JsonValueKind.Null);
        status.GetProperty("refreshTokenExpiresAt").ValueKind.ShouldBe(JsonValueKind.Null);
        status.GetProperty("reconnectSoon").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Status_Connected_ReturnsTheLoginDates()
    {
        await ConnectAsync();

        var status = await GetStatusAsync();

        var authorizedAt = status.GetProperty("authorizedAt").GetDateTimeOffset();
        authorizedAt.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        status.GetProperty("refreshTokenExpiresAt").GetDateTimeOffset().ShouldBe(authorizedAt.AddDays(180));
        status.GetProperty("reconnectSoon").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Disconnect_Connected_Returns204AndForgetsTheAccount()
    {
        await ConnectAsync();

        using var response = await browser.DeleteAsync("/auth/spotify");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await GetStatusAsync()).GetProperty("connected").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Disconnect_NothingConnected_Returns204()
    {
        using var response = await browser.DeleteAsync("/auth/spotify");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    private async Task<string> StartLoginAsync()
    {
        using var response = await browser.GetAsync("/auth/spotify/login");
        return HttpUtility.ParseQueryString(response.Headers.Location!.Query)["state"]!;
    }

    private async Task ConnectAsync()
    {
        var state = await StartLoginAsync();
        using var response = await browser.GetAsync($"/auth/spotify/callback?code=the-code&state={state}");
        ShouldRedirectToDashboard(response, "connected");
    }

    private async Task<JsonElement> GetStatusAsync() =>
        await browser.GetFromJsonAsync<JsonElement>("/auth/spotify/status");

    private static void ShouldRedirectToDashboard(HttpResponseMessage response, string flag)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location.ShouldBe(new Uri($"{SyncifyApiFactory.WebBaseUrl}/?spotify={flag}"));
    }
}
