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

namespace Syncify.Api.Tests.Dev;

/// <summary>
/// The dev link and sync endpoints on the real app and database. Spotify's playlist API is the WireMock fake with
/// recorded responses; YouTube and the catalog search are stubbed, since their clients have their own tests.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class DevLinkEndpointsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string ListId = "PLOp8kZQdZGQs";
    private const string NewTrackId = "1newTrackNotInThePlaylist";

    // Already in the recorded playlist items (Playlists/items.json).
    private const string ExistingTrackId = "5Cmg8c4WWohkaXwIYGL20n";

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
        browser.Dispose();
        await app.DisposeAsync();
        await factory.DisposeAsync();
        spotify.Dispose();
    }

    [Theory]
    [InlineData("not a link")]
    [InlineData("https://example.com/playlist?list=PLOp8kZQdZGQs")]
    public async Task PostLinks_InvalidLink_Returns400(string link)
    {
        using var response = await browser.PostAsync($"/dev/links?link={Uri.EscapeDataString(link)}", null);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        spotify.RequestCount(SpotifyFake.CreatePlaylistPath).ShouldBe(0);
    }

    [Fact]
    public async Task PostLinks_NotConnected_Returns409WithoutCreatingAPlaylist()
    {
        using var response = await LinkAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        spotify.RequestCount(SpotifyFake.CreatePlaylistPath).ShouldBe(0);
    }

    [Fact]
    public async Task PostLinks_YouTubePlaylistPrivate_Returns404()
    {
        await ConnectAsync();
        youTube.Result = YouTubePlaylistResult.Failure(YouTubeError.NotFound);

        using var response = await LinkAsync();

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        spotify.RequestCount(SpotifyFake.CreatePlaylistPath).ShouldBe(0);
    }

    [Fact]
    public async Task PostLinks_Connected_CreatesAPrivatePlaylistOnceAndReturnsTheSameLinkAfterwards()
    {
        await ConnectAsync();

        using var first = await LinkAsync();
        using var second = await LinkAsync();

        first.StatusCode.ShouldBe(HttpStatusCode.Created);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        var created = await first.Content.ReadFromJsonAsync<JsonElement>();
        var again = await second.Content.ReadFromJsonAsync<JsonElement>();
        again.GetProperty("id").GetGuid().ShouldBe(created.GetProperty("id").GetGuid());
        created.GetProperty("youTubePlaylistId").GetString().ShouldBe(ListId);
        created.GetProperty("spotifyPlaylistId").GetString().ShouldBe(SpotifyFake.PlaylistId);
        created.GetProperty("spotifyPlaylistUrl").GetString().ShouldBe($"https://open.spotify.com/playlist/{SpotifyFake.PlaylistId}");
        first.Headers.Location!.ToString().ShouldBe($"/dev/links/{created.GetProperty("id").GetGuid()}");

        var request = JsonDocument.Parse(spotify.RequestBodies(SpotifyFake.CreatePlaylistPath, "POST").ShouldHaveSingleItem()).RootElement;
        request.GetProperty("name").GetString().ShouldBe("Stub playlist");
        request.GetProperty("description").GetString().ShouldBe("Synced from YouTube by Syncify");
        request.GetProperty("public").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task PostSync_LinkedPlaylist_AddsTheNewMatchAndTheSecondRunAddsNothing()
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();

        var first = await SyncAsync(linkId);
        var second = await SyncAsync(linkId);

        first.GetProperty("status").GetString().ShouldBe("Completed");
        var counts = first.GetProperty("summary").GetProperty("counts");
        counts.GetProperty("added").GetInt32().ShouldBe(1);
        counts.GetProperty("matched").GetInt32().ShouldBe(2);
        counts.GetProperty("notFound").GetInt32().ShouldBe(1);
        counts.GetProperty("unavailable").GetInt32().ShouldBe(1);
        counts.GetProperty("stillToSearch").GetInt32().ShouldBe(0);

        var added = JsonDocument.Parse(spotify.RequestBodies(SpotifyFake.PlaylistItemsPath, "POST").ShouldHaveSingleItem()).RootElement;
        added.GetProperty("uris").EnumerateArray().Select(uri => uri.GetString()).ShouldBe([$"spotify:track:{NewTrackId}"]);

        second.GetProperty("status").GetString().ShouldBe("Completed");
        second.GetProperty("summary").GetProperty("counts").GetProperty("added").GetInt32().ShouldBe(0);
        spotify.RequestBodies(SpotifyFake.PlaylistItemsPath, "POST").Count.ShouldBe(1);
        search.Queries.Count(query => query == StubSearch.NewTrackQuery).ShouldBe(1);
    }

    [Fact]
    public async Task PostSync_SpotifyPlaylistDeleted_ReportsItWithoutCreatingAnother()
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        spotify.DeletePlaylist();

        var result = await SyncAsync(linkId);

        result.GetProperty("status").GetString().ShouldBe("SpotifyPlaylistMissing");
        spotify.RequestCount(SpotifyFake.CreatePlaylistPath).ShouldBe(1);
    }

    [Fact]
    public async Task PostSync_UnknownLink_Returns404()
    {
        using var response = await browser.PostAsync($"/dev/links/{Guid.NewGuid()}/sync", null);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteAuthSpotify_AfterASync_DeletesTheLinks()
    {
        await ConnectAsync();
        var linkId = await CreateLinkAsync();
        await SyncAsync(linkId);

        using var disconnect = await browser.DeleteAsync("/auth/spotify");

        disconnect.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var sync = await browser.PostAsync($"/dev/links/{linkId}/sync", null);
        sync.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    private Task<HttpResponseMessage> LinkAsync() =>
        browser.PostAsync($"/dev/links?link={Uri.EscapeDataString($"https://www.youtube.com/playlist?list={ListId}")}", null);

    private async Task<Guid> CreateLinkAsync()
    {
        using var response = await LinkAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> SyncAsync(Guid linkId)
    {
        using var response = await browser.PostAsync($"/dev/links/{linkId}/sync", null);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task ConnectAsync()
    {
        using var login = await browser.GetAsync("/auth/spotify/login");
        var state = HttpUtility.ParseQueryString(login.Headers.Location!.Query)["state"];
        using var callback = await browser.GetAsync($"/auth/spotify/callback?code=the-code&state={state}");
        callback.Headers.Location!.Query.ShouldBe("?spotify=connected");
    }

    private sealed class StubYouTube : IYouTubeClient
    {
        public YouTubePlaylistResult Result { get; set; } = YouTubePlaylistResult.Success(new YouTubePlaylist(
            YouTubePlaylistId.TryParse(ListId, out var id) ? id : throw new InvalidOperationException(),
            "Stub playlist",
            "Owner",
            [
                new("video00001", "Otilia - Bilionera", "Label", TimeSpan.FromSeconds(180), 0, VideoAvailability.Available),
                new("video00002", "Delia - Ce are ea", "Label", TimeSpan.FromSeconds(200), 1, VideoAvailability.Available),
                new("video00003", "Deleted video", null, null, 2, VideoAvailability.Unavailable),
                new("video00004", "Nimeni - Nimic", "Label", TimeSpan.FromSeconds(150), 3, VideoAvailability.Available),
            ]));

        public Task<YouTubePlaylistResult> GetPlaylistAsync(YouTubePlaylistId playlistId, CancellationToken cancellationToken) =>
            Task.FromResult(Result);
    }

    private sealed class StubSearch : ISpotifyClient
    {
        public const string NewTrackQuery = "track:bilionera artist:otilia";

        private readonly List<string> queries = [];

        public IReadOnlyList<string> Queries
        {
            get
            {
                lock (queries)
                {
                    return [.. queries];
                }
            }
        }

        public Task<SpotifySearchResult> SearchTracksAsync(string query, CancellationToken cancellationToken)
        {
            lock (queries)
            {
                queries.Add(query);
            }

            IReadOnlyList<SpotifyTrack> tracks = query switch
            {
                NewTrackQuery => [new(NewTrackId, "Bilionera", ["Otilia"], TimeSpan.FromSeconds(180), "Bilionera")],
                "track:ce are ea artist:delia" => [new(ExistingTrackId, "Ce are ea", ["Delia"], TimeSpan.FromSeconds(200), "Ce are ea")],
                _ => [],
            };
            return Task.FromResult(SpotifySearchResult.Success(tracks));
        }
    }
}
