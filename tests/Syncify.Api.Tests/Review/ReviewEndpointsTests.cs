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
using Syncify.Application.YouTube;
using Syncify.Domain.Playlists;
using Syncify.TestSupport;

namespace Syncify.Api.Tests.Review;

/// <summary>
/// The /review endpoints on the real app, database and background runner. Spotify's playlist API is the WireMock fake;
/// YouTube and the catalog search are stubbed. Every Spotify name and ID here is made up.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ReviewEndpointsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string ListId = "PLOp8kZQdZGQs";
    private const string ReviewedVideo = "videoRev001";
    private const string SecondReviewedVideo = "videoRev002";
    private const string MatchedVideo = "videoMat001";
    private const string ReviewTrackId = "fakeTrack0000000000077";
    private const string SecondReviewTrackId = "fakeTrack0000000000078";
    private const string MatchedTrackId = "fakeTrack0000000000079";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly SpotifyFake spotify = new();
    private SyncifyApiFactory factory = null!;
    private WebApplicationFactory<Program> app = null!;
    private HttpClient browser = null!;

    public async Task InitializeAsync()
    {
        factory = new SyncifyApiFactory(await postgres.CreateDatabaseAsync(), spotify.Url);
        app = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IYouTubeClient>();
            services.AddSingleton<IYouTubeClient>(new StubYouTube());
            services.RemoveAll<ISpotifyClient>();
            services.AddSingleton<ISpotifyClient>(new StubSearch());
        }));
        browser = app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public async Task DisposeAsync()
    {
        browser.Dispose();
        await app.DisposeAsync();
        await factory.DisposeAsync();
        spotify.Dispose();
    }

    [Fact]
    public async Task GetReview_NothingAwaitingReview_ReturnsAnEmptyList()
    {
        using var response = await browser.GetAsync("/review");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task GetReview_AfterASync_ReturnsEachVideoInPlaylistOrderWithItsPlaylistAndCandidate()
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        var lastRun = (await SyncToIdleAsync(linkId)).GetProperty("lastRun").GetProperty("counts");
        lastRun.GetProperty("needsReview").GetInt32().ShouldBe(2);

        var reviews = (await browser.GetFromJsonAsync<JsonElement>("/review")).EnumerateArray().ToList();

        reviews.Select(review => review.GetProperty("videoId").GetString()).ShouldBe([ReviewedVideo, SecondReviewedVideo]);
        var review = reviews[0];
        review.EnumerateObject().Select(property => property.Name).ShouldBe(
            ["videoId", "youTubeVideoUrl", "videoTitle", "channelTitle", "playlists", "candidate", "foundAt"]);
        review.GetProperty("youTubeVideoUrl").GetString().ShouldBe($"https://www.youtube.com/watch?v={ReviewedVideo}");
        review.GetProperty("videoTitle").GetString().ShouldBe("Fake Artist - Fake Song (Videoclip Oficial)");
        review.GetProperty("channelTitle").GetString().ShouldBe("Fake Label");
        var playlist = review.GetProperty("playlists").EnumerateArray().ShouldHaveSingleItem();
        playlist.GetProperty("id").GetGuid().ShouldBe(linkId);
        playlist.GetProperty("youTubePlaylistId").GetString().ShouldBe(ListId);
        playlist.GetProperty("youTubePlaylistUrl").GetString().ShouldBe($"https://www.youtube.com/playlist?list={ListId}");
        playlist.GetProperty("position").GetInt32().ShouldBe(0);
        var candidate = review.GetProperty("candidate");
        candidate.EnumerateObject().Select(property => property.Name).ShouldBe(["spotifyTrackUrl", "name", "artists", "durationMs"]);
        candidate.GetProperty("spotifyTrackUrl").GetString().ShouldBe($"https://open.spotify.com/track/{ReviewTrackId}");
        candidate.GetProperty("name").GetString().ShouldBe("Fake Song - Remix");
        candidate.GetProperty("artists").EnumerateArray().Select(artist => artist.GetString()).ShouldBe(["Fake Artist"]);
        candidate.GetProperty("durationMs").GetInt64().ShouldBe(185_000);
    }

    [Fact]
    public async Task PostAccept_VideoAwaitingReview_Returns204AndTheNextSyncAddsTheCandidate()
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        await SyncToIdleAsync(linkId);
        var addsBefore = spotify.RequestBodies(SpotifyFake.PlaylistItemsPath, "POST").Count;

        using var accept = await browser.PostAsync($"/review/{ReviewedVideo}/accept", null);

        accept.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        spotify.RequestBodies(SpotifyFake.PlaylistItemsPath, "POST").Count.ShouldBe(addsBefore);
        (await browser.GetFromJsonAsync<JsonElement>("/review")).EnumerateArray()
            .Select(review => review.GetProperty("videoId").GetString()).ShouldBe([SecondReviewedVideo]);

        var counts = (await SyncToIdleAsync(linkId)).GetProperty("lastRun").GetProperty("counts");

        counts.GetProperty("added").GetInt32().ShouldBe(1);
        counts.GetProperty("matched").GetInt32().ShouldBe(2);
        counts.GetProperty("needsReview").GetInt32().ShouldBe(1);
        var added = JsonDocument.Parse(spotify.RequestBodies(SpotifyFake.PlaylistItemsPath, "POST").Last()).RootElement;
        added.GetProperty("uris").EnumerateArray().Select(uri => uri.GetString()).ShouldBe([$"spotify:track:{ReviewTrackId}"]);
    }

    [Fact]
    public async Task PostReject_VideoAwaitingReview_Returns204AndTheNextSyncCountsItNotFound()
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        await SyncToIdleAsync(linkId);

        using var reject = await browser.PostAsync($"/review/{ReviewedVideo}/reject", null);

        reject.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var counts = (await SyncToIdleAsync(linkId)).GetProperty("lastRun").GetProperty("counts");
        counts.GetProperty("added").GetInt32().ShouldBe(0);
        counts.GetProperty("needsReview").GetInt32().ShouldBe(1);
        counts.GetProperty("notFound").GetInt32().ShouldBe(1);
    }

    [Theory]
    [InlineData("accept")]
    [InlineData("reject")]
    public async Task PostAnswer_VideoNotAwaitingReview_Returns404Problem(string answer)
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        await SyncToIdleAsync(linkId);

        using var unknown = await browser.PostAsync($"/review/unknownVid1/{answer}", null);
        using var matched = await browser.PostAsync($"/review/{MatchedVideo}/{answer}", null);

        (await ShouldBeProblemAsync(unknown, HttpStatusCode.NotFound)).GetProperty("title").GetString().ShouldBe("Not awaiting review");
        await ShouldBeProblemAsync(matched, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("accept", "accept")]
    [InlineData("reject", "accept")]
    [InlineData("accept", "reject")]
    public async Task PostAnswer_Twice_Returns404TheSecondTime(string first, string second)
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        await SyncToIdleAsync(linkId);

        using var firstResponse = await browser.PostAsync($"/review/{ReviewedVideo}/{first}", null);
        using var secondResponse = await browser.PostAsync($"/review/{ReviewedVideo}/{second}", null);

        firstResponse.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await ShouldBeProblemAsync(secondResponse, HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("accept", "not%20an%20id")]
    [InlineData("reject", "dots.not.allowed")]
    [InlineData("accept", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task PostAnswer_InvalidVideoId_Returns400Problem(string answer, string videoId)
    {
        using var response = await browser.PostAsync($"/review/{videoId}/{answer}", null);

        (await ShouldBeProblemAsync(response, HttpStatusCode.BadRequest)).GetProperty("title").GetString().ShouldBe("Invalid video ID");
    }

    [Fact]
    public async Task DeleteAuthSpotify_VideosAwaitingReview_DeletesThem()
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        await SyncToIdleAsync(linkId);

        using var disconnect = await browser.DeleteAsync("/auth/spotify");

        disconnect.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await browser.GetFromJsonAsync<JsonElement>("/review")).GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task DeletePlaylist_OnlyLinkWithTheVideos_DeletesTheirReviews()
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        await SyncToIdleAsync(linkId);

        using var unlink = await browser.DeleteAsync($"/playlists/{linkId}");

        unlink.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await browser.GetFromJsonAsync<JsonElement>("/review")).GetArrayLength().ShouldBe(0);
    }

    private static async Task<JsonElement> ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        response.StatusCode.ShouldBe(status);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("status").GetInt32().ShouldBe((int)status);
        return problem;
    }

    private async Task<Guid> CreateLinkAsync()
    {
        using var response = await browser.PostAsJsonAsync("/playlists", new { youTubeLink = ListId });
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> SyncToIdleAsync(Guid id)
    {
        var before = (await GetLinkAsync(id)).GetProperty("lastRun");
        var previousFinish = before.ValueKind == JsonValueKind.Null ? (DateTimeOffset?)null : before.GetProperty("finishedAt").GetDateTimeOffset();
        using var response = await browser.PostAsync($"/playlists/{id}/sync", null);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        using var deadline = new CancellationTokenSource(Timeout);
        while (true)
        {
            var link = await GetLinkAsync(id);
            var lastRun = link.GetProperty("lastRun");
            if (link.GetProperty("state").GetString() == "Idle"
                && lastRun.ValueKind != JsonValueKind.Null
                && lastRun.GetProperty("finishedAt").GetDateTimeOffset() != previousFinish)
            {
                lastRun.GetProperty("outcome").GetString().ShouldBe("Completed");
                return link;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
        }
    }

    private async Task<JsonElement> GetLinkAsync(Guid id) => await browser.GetFromJsonAsync<JsonElement>($"/playlists/{id}");

    private async Task ConnectAsync()
    {
        using var login = await browser.GetAsync("/auth/spotify/login");
        var state = HttpUtility.ParseQueryString(login.Headers.Location!.Query)["state"];
        using var callback = await browser.GetAsync($"/auth/spotify/callback?code=the-code&state={state}");
        callback.Headers.Location!.Query.ShouldBe("?spotify=connected");
    }

    private sealed class StubYouTube : IYouTubeClient
    {
        public Task<YouTubePlaylistResult> GetPlaylistAsync(YouTubePlaylistId playlistId, CancellationToken cancellationToken) =>
            Task.FromResult(YouTubePlaylistResult.Success(new YouTubePlaylist(
                playlistId,
                "Stub playlist",
                "Owner",
                [
                    new(ReviewedVideo, "Fake Artist - Fake Song (Videoclip Oficial)", "Fake Label", TimeSpan.FromSeconds(185), 0, VideoAvailability.Available),
                    new(MatchedVideo, "Matched Artist - Matched Song", "Fake Label", TimeSpan.FromSeconds(200), 1, VideoAvailability.Available),
                    new(SecondReviewedVideo, "Other Artist - Other Song", "Fake Label", TimeSpan.FromSeconds(190), 2, VideoAvailability.Available),
                ])));
    }

    /// <summary>Finds the exact recording for the matched video and only a remix for the other two.</summary>
    private sealed class StubSearch : ISpotifyClient
    {
        public Task<SpotifySearchResult> SearchTracksAsync(string query, CancellationToken cancellationToken)
        {
            IReadOnlyList<SpotifyTrack> tracks = query switch
            {
                _ when query.Contains("fake song", StringComparison.Ordinal) =>
                    [new(ReviewTrackId, "Fake Song - Remix", ["Fake Artist"], TimeSpan.FromSeconds(185), "Fake Album")],
                _ when query.Contains("other song", StringComparison.Ordinal) =>
                    [new(SecondReviewTrackId, "Other Song - Remix", ["Other Artist"], TimeSpan.FromSeconds(190), "Fake Album")],
                _ when query.Contains("matched song", StringComparison.Ordinal) =>
                    [new(MatchedTrackId, "Matched Song", ["Matched Artist"], TimeSpan.FromSeconds(200), "Fake Album")],
                _ => [],
            };
            return Task.FromResult(SpotifySearchResult.Success(tracks));
        }
    }
}
