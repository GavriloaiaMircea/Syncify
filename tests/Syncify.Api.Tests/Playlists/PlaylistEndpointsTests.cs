using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Syncify.Api.Tests.Spotify;
using Syncify.Application.Spotify;
using Syncify.Application.Sync;
using Syncify.Application.YouTube;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;
using Syncify.TestSupport;

namespace Syncify.Api.Tests.Playlists;

/// <summary>
/// The /playlists endpoints on the real app, database and background runner. Spotify's playlist API is the WireMock
/// fake with synthetic fixtures; YouTube and the catalog search are stubbed, since their clients have their own tests.
/// Background syncs are awaited by polling the link until it is idle, never by sleeping a fixed time.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PlaylistEndpointsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string ListId = "PLOp8kZQdZGQs";
    private const string OtherListId = "PLsecondPlaylist01";
    private const string NewTrackId = "fakeTrack0000000000099";

    // Already in the playlist items fixture (Playlists/items.json).
    private const string ExistingTrackId = "fakeTrack0000000000001";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly SpotifyFake spotify = new();
    private readonly StubYouTube youTube = new();
    private readonly StubSearch search = new();
    private SyncifyApiFactory factory = null!;
    private WebApplicationFactory<Program> app = null!;
    private HttpClient browser = null!;

    public async Task InitializeAsync()
    {
        factory = new SyncifyApiFactory(await postgres.CreateDatabaseAsync(), spotify.Url);
        app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IYouTubeClient>();
            services.AddSingleton<IYouTubeClient>(youTube);
            services.RemoveAll<ISpotifyClient>();
            services.AddSingleton<ISpotifyClient>(search);
        }));
        browser = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public async Task DisposeAsync()
    {
        youTube.ReleaseReads();
        browser.Dispose();
        await app.DisposeAsync();
        await factory.DisposeAsync();
        spotify.Dispose();
    }

    [Theory]
    [InlineData("""{"youTubeLink":"not a link"}""")]
    [InlineData("""{"youTubeLink":"https://example.com/playlist?list=PLOp8kZQdZGQs"}""")]
    [InlineData("""{"youTubeLink":""}""")]
    [InlineData("{}")]
    public async Task PostPlaylists_InvalidLink_Returns400Problem(string body)
    {
        using var response = await browser.PostAsync("/playlists", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        await ShouldBeProblemAsync(response, HttpStatusCode.BadRequest);
        spotify.RequestCount(SpotifyFake.CreatePlaylistPath).ShouldBe(0);
    }

    [Fact]
    public async Task PostPlaylists_NotConnected_Returns409WithoutCreatingAPlaylist()
    {
        using var response = await LinkAsync(ListId);

        await ShouldBeProblemAsync(response, HttpStatusCode.Conflict);
        spotify.RequestCount(SpotifyFake.CreatePlaylistPath).ShouldBe(0);
    }

    [Fact]
    public async Task PostPlaylists_YouTubePlaylistPrivate_Returns404SayingItMustBePublicOrUnlisted()
    {
        await ConnectAsync();
        youTube.Result = YouTubePlaylistResult.Failure(YouTubeError.NotFound);

        using var response = await LinkAsync(ListId);

        var problem = await ShouldBeProblemAsync(response, HttpStatusCode.NotFound);
        problem.GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("public or unlisted");
        spotify.RequestCount(SpotifyFake.CreatePlaylistPath).ShouldBe(0);
    }

    [Fact]
    public async Task PostPlaylists_SpotifyRefusesToCreate_Returns403()
    {
        await ConnectAsync();
        spotify.ForbidPlaylistCreation();

        using var response = await LinkAsync(ListId);

        await ShouldBeProblemAsync(response, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PostPlaylists_SpotifyRateLimited_Returns503WithRetryAfter()
    {
        await ConnectAsync();
        spotify.RateLimitPlaylistCreation();

        using var response = await LinkAsync(ListId);

        await ShouldBeProblemAsync(response, HttpStatusCode.ServiceUnavailable);
        response.Headers.RetryAfter!.Delta.ShouldBe(TimeSpan.FromDays(1));
    }

    [Fact]
    public async Task PostPlaylists_Connected_Returns201ThenTheSameLinkWith200()
    {
        await ConnectAsync();

        using var first = await LinkAsync($"https://www.youtube.com/playlist?list={ListId}");
        using var second = await LinkAsync(ListId);

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        var created = await first.Content.ReadFromJsonAsync<JsonElement>();
        var again = await second.Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();
        again.GetProperty("id").GetGuid().ShouldBe(id);
        first.Headers.Location!.ToString().ShouldEndWith($"/playlists/{id}");
        created.GetProperty("youTubePlaylistId").GetString().ShouldBe(ListId);
        created.GetProperty("youTubePlaylistUrl").GetString().ShouldBe($"https://www.youtube.com/playlist?list={ListId}");
        created.GetProperty("spotifyPlaylistUrl").GetString().ShouldBe($"https://open.spotify.com/playlist/{SpotifyFake.PlaylistId}");
        created.GetProperty("state").GetString().ShouldBe("Idle");
        created.GetProperty("retryNotBefore").ValueKind.ShouldBe(JsonValueKind.Null);
        created.GetProperty("lastRun").ValueKind.ShouldBe(JsonValueKind.Null);

        var request = JsonDocument.Parse(spotify.RequestBodies(SpotifyFake.CreatePlaylistPath, "POST").ShouldHaveSingleItem()).RootElement;
        request.GetProperty("public").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task GetPlaylists_TwoLinks_ReturnsBothWithOnlyIdsUrlsStateAndRunSummary()
    {
        await ConnectAsync();
        var first = await CreateLinkAsync(ListId);
        var second = await CreateLinkAsync(OtherListId);
        await SyncToIdleAsync(first);

        using var response = await browser.GetAsync("/playlists");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var links = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
        links.Select(link => link.GetProperty("id").GetGuid()).ShouldBe([first, second]);
        links[0].EnumerateObject().Select(property => property.Name).ShouldBe(
            ["id", "youTubePlaylistId", "youTubePlaylistUrl", "spotifyPlaylistUrl", "createdAt", "state", "retryNotBefore", "lastRun"]);
        links[0].GetProperty("lastRun").EnumerateObject().Select(property => property.Name).ShouldBe(
            ["startedAt", "finishedAt", "outcome", "counts"]);
        links[1].GetProperty("lastRun").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task GetPlaylist_UnknownId_Returns404Problem()
    {
        using var response = await browser.GetAsync($"/playlists/{Guid.NewGuid()}");

        await ShouldBeProblemAsync(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PostSync_LinkedPlaylist_Returns202AndTheBackgroundRunAddsTheNewMatch()
    {
        await ConnectAsync();
        var id = await CreateLinkAsync(ListId);

        using var response = await browser.PostAsync($"/playlists/{id}/sync", null);

        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        response.Headers.Location!.ToString().ShouldEndWith($"/playlists/{id}");
        var accepted = await response.Content.ReadFromJsonAsync<JsonElement>();
        accepted.GetProperty("state").GetString().ShouldBeOneOf("Queued", "Running", "Idle");

        var link = await WaitUntilIdleAsync(id);
        var lastRun = link.GetProperty("lastRun");
        lastRun.GetProperty("outcome").GetString().ShouldBe("Completed");
        var counts = lastRun.GetProperty("counts");
        counts.GetProperty("added").GetInt32().ShouldBe(1);
        counts.GetProperty("matched").GetInt32().ShouldBe(2);
        counts.GetProperty("notFound").GetInt32().ShouldBe(1);
        counts.GetProperty("unavailable").GetInt32().ShouldBe(1);
        var added = JsonDocument.Parse(spotify.RequestBodies(SpotifyFake.PlaylistItemsPath, "POST").ShouldHaveSingleItem()).RootElement;
        added.GetProperty("uris").EnumerateArray().Select(uri => uri.GetString()).ShouldBe([$"spotify:track:{NewTrackId}"]);
    }

    [Fact]
    public async Task PostSync_WhileRunningOrQueued_Returns409()
    {
        await ConnectAsync();
        var running = await CreateLinkAsync(ListId);
        var queued = await CreateLinkAsync(OtherListId);
        var reached = youTube.HoldReads();

        using var start = await browser.PostAsync($"/playlists/{running}/sync", null);
        await reached.WaitAsync(Timeout);
        using var again = await browser.PostAsync($"/playlists/{running}/sync", null);
        using var queue = await browser.PostAsync($"/playlists/{queued}/sync", null);
        using var queueAgain = await browser.PostAsync($"/playlists/{queued}/sync", null);
        var runningState = (await GetLinkAsync(running)).GetProperty("state").GetString();
        var queuedState = (await GetLinkAsync(queued)).GetProperty("state").GetString();

        start.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await ShouldBeProblemAsync(again, HttpStatusCode.Conflict)).GetProperty("title").GetString().ShouldBe("Sync already running");
        queue.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await ShouldBeProblemAsync(queueAgain, HttpStatusCode.Conflict)).GetProperty("title").GetString().ShouldBe("Sync already queued");
        runningState.ShouldBe("Running");
        queuedState.ShouldBe("Queued");

        youTube.ReleaseReads();
        await WaitUntilIdleAsync(running);
        (await WaitUntilIdleAsync(queued)).GetProperty("lastRun").GetProperty("outcome").GetString().ShouldBe("Completed");
    }

    [Fact]
    public async Task PostSync_AfterARateLimitedRun_Returns429WithRetryAfterUntilTheStoredTime()
    {
        await ConnectAsync();
        var id = await CreateLinkAsync(ListId);
        search.RateLimitFor = TimeSpan.FromHours(1);

        var link = await SyncToIdleAsync(id);
        using var early = await browser.PostAsync($"/playlists/{id}/sync", null);

        link.GetProperty("lastRun").GetProperty("outcome").GetString().ShouldBe("RateLimited");
        var retryNotBefore = link.GetProperty("retryNotBefore").GetDateTimeOffset();
        retryNotBefore.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(50));
        var problem = await ShouldBeProblemAsync(early, (HttpStatusCode)429);
        problem.GetProperty("retryNotBefore").GetDateTimeOffset().ShouldBe(retryNotBefore);
        early.Headers.RetryAfter!.Delta!.Value.ShouldBeInRange(TimeSpan.FromMinutes(50), TimeSpan.FromHours(1));
    }

    [Fact]
    public async Task PostSync_UnknownLink_Returns404Problem()
    {
        using var response = await browser.PostAsync($"/playlists/{Guid.NewGuid()}/sync", null);

        await ShouldBeProblemAsync(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PostSync_NotConnected_Returns409Problem()
    {
        var id = await StoreLinkWithoutConnectingAsync();

        using var response = await browser.PostAsync($"/playlists/{id}/sync", null);

        (await ShouldBeProblemAsync(response, HttpStatusCode.Conflict)).GetProperty("title").GetString().ShouldBe("Spotify not connected");
        (await GetLinkAsync(id)).GetProperty("state").GetString().ShouldBe("Idle");
    }

    [Fact]
    public async Task DeletePlaylist_SyncedLink_Returns204AndForgetsItButLeavesTheSpotifyPlaylist()
    {
        await ConnectAsync();
        var id = await CreateLinkAsync(ListId);
        await SyncToIdleAsync(id);

        using var response = await browser.DeleteAsync($"/playlists/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var get = await browser.GetAsync($"/playlists/{id}");
        get.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        spotify.RequestCount($"/v1/playlists/{SpotifyFake.PlaylistId}/followers").ShouldBe(0);
        spotify.RequestCount($"/v1/playlists/{SpotifyFake.PlaylistId}").ShouldBe(0);
    }

    [Fact]
    public async Task DeletePlaylist_UnknownLink_Returns404Problem()
    {
        using var response = await browser.DeleteAsync($"/playlists/{Guid.NewGuid()}");

        await ShouldBeProblemAsync(response, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteAuthSpotify_AfterASync_DeletesTheLinks()
    {
        await ConnectAsync();
        var id = await CreateLinkAsync(ListId);
        await SyncToIdleAsync(id);

        using var disconnect = await browser.DeleteAsync("/auth/spotify");

        disconnect.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await browser.GetFromJsonAsync<JsonElement>("/playlists")).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task DevLinks_Removed_Return404()
    {
        using var link = await browser.PostAsync($"/dev/links?link={ListId}", null);

        link.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private static async Task<JsonElement> ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        response.StatusCode.ShouldBe(status);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("status").GetInt32().ShouldBe((int)status);
        return problem;
    }

    private Task<HttpResponseMessage> LinkAsync(string youTubeLink) =>
        browser.PostAsJsonAsync("/playlists", new { youTubeLink });

    private async Task<Guid> CreateLinkAsync(string listId)
    {
        using var response = await LinkAsync(listId);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> StoreLinkWithoutConnectingAsync()
    {
        var link = PlaylistLink.Create(Parse(ListId), SpotifyFake.PlaylistId, TimeProvider.System);
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IPlaylistSyncStore>().AddLinkAsync(link, CancellationToken.None);
        return link.Id;
    }

    private async Task<JsonElement> SyncToIdleAsync(Guid id)
    {
        using var response = await browser.PostAsync($"/playlists/{id}/sync", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        return await WaitUntilIdleAsync(id);
    }

    private async Task<JsonElement> GetLinkAsync(Guid id) => await browser.GetFromJsonAsync<JsonElement>($"/playlists/{id}");

    // Polls the condition the dashboard will poll; the run itself takes milliseconds against the fakes.
    private async Task<JsonElement> WaitUntilIdleAsync(Guid id)
    {
        using var deadline = new CancellationTokenSource(Timeout);
        while (true)
        {
            var link = await GetLinkAsync(id);
            if (link.GetProperty("state").GetString() == "Idle" && link.GetProperty("lastRun").ValueKind != JsonValueKind.Null)
            {
                return link;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
        }
    }

    private async Task ConnectAsync()
    {
        using var login = await browser.GetAsync("/auth/spotify/login");
        var state = HttpUtility.ParseQueryString(login.Headers.Location!.Query)["state"];
        using var callback = await browser.GetAsync($"/auth/spotify/callback?code=the-code&state={state}");
        callback.Headers.Location!.Query.ShouldBe("?spotify=connected");
    }

    private static YouTubePlaylistId Parse(string id) =>
        YouTubePlaylistId.TryParse(id, out var parsed) ? parsed : throw new InvalidOperationException();

    private sealed class StubYouTube : IYouTubeClient
    {
        private volatile TaskCompletionSource? reached;
        private readonly TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public YouTubePlaylistResult Result { get; set; } = YouTubePlaylistResult.Success(new YouTubePlaylist(
            Parse(ListId),
            "Stub playlist",
            "Owner",
            [
                new("video00001", "Otilia - Bilionera", "Label", TimeSpan.FromSeconds(180), 0, VideoAvailability.Available),
                new("video00002", "Delia - Ce are ea", "Label", TimeSpan.FromSeconds(200), 1, VideoAvailability.Available),
                new("video00003", "Deleted video", null, null, 2, VideoAvailability.Unavailable),
                new("video00004", "Nimeni - Nimic", "Label", TimeSpan.FromSeconds(150), 3, VideoAvailability.Available),
            ]));

        /// <summary>Holds every read from now on until <see cref="ReleaseReads"/>; the task completes when one arrives.</summary>
        public Task HoldReads()
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            reached = signal;
            return signal.Task;
        }

        public void ReleaseReads() => release.TrySetResult();

        public async Task<YouTubePlaylistResult> GetPlaylistAsync(YouTubePlaylistId playlistId, CancellationToken cancellationToken)
        {
            if (reached is { } signal)
            {
                signal.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }

            return Result;
        }
    }

    private sealed class StubSearch : ISpotifyClient
    {
        /// <summary>When set, every search is rate limited for this long.</summary>
        public TimeSpan? RateLimitFor { get; set; }

        public Task<SpotifySearchResult> SearchTracksAsync(string query, CancellationToken cancellationToken)
        {
            if (RateLimitFor is { } wait)
            {
                return Task.FromResult(SpotifySearchResult.RateLimited(wait));
            }

            IReadOnlyList<SpotifyTrack> tracks = query switch
            {
                "track:bilionera artist:otilia" => [new(NewTrackId, "Bilionera", ["Otilia"], TimeSpan.FromSeconds(180), "Bilionera")],
                "track:ce are ea artist:delia" => [new(ExistingTrackId, "Ce are ea", ["Delia"], TimeSpan.FromSeconds(200), "Ce are ea")],
                _ => [],
            };
            return Task.FromResult(SpotifySearchResult.Success(tracks));
        }
    }
}
