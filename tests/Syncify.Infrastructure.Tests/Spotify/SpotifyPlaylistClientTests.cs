using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Spotify;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Spotify.Playlists;
using WireMock;

namespace Syncify.Infrastructure.Tests.Spotify;

public sealed class SpotifyPlaylistClientTests : IDisposable
{
    private const string PlaylistId = SpotifyApiFake.PlaylistId;

    private readonly SpotifyApiFake api = new();
    private readonly InMemorySpotifyConnectionStore store = new();

    public void Dispose() => api.Dispose();

    [Fact]
    public async Task CreatePlaylistAsync_RecordedResponse_ReturnsTheIdAndSpotifyUrl()
    {
        var result = await Client().CreatePlaylistAsync("Syncify test (safe to delete)", "description", CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(new SpotifyCreatedPlaylist(
            PlaylistId, new Uri("https://open.spotify.com/playlist/fakePlaylistId00000001")));
    }

    [Fact]
    public async Task CreatePlaylistAsync_Always_PostsAPrivatePlaylistWithTheRefreshedUserToken()
    {
        await Client().CreatePlaylistAsync("My mix", "From YouTube", CancellationToken.None);

        var request = api.RequestsTo(SpotifyApiFake.CreatePlaylistPath).ShouldHaveSingleItem();
        request.Method.ShouldBe("POST");
        SpotifyApiFake.Header(request, "Authorization").ShouldBe($"Bearer {SpotifyApiFake.RefreshedAccessToken}");
        using var body = JsonDocument.Parse(request.Body!);
        body.RootElement.GetProperty("name").GetString().ShouldBe("My mix");
        body.RootElement.GetProperty("description").GetString().ShouldBe("From YouTube");
        body.RootElement.GetProperty("public").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task CreatePlaylistAsync_TwoCalls_RefreshTheTokenOnce()
    {
        var client = Client();

        await client.CreatePlaylistAsync("one", null, CancellationToken.None);
        await client.CreatePlaylistAsync("two", null, CancellationToken.None);

        RefreshRequests().Count.ShouldBe(1);
    }

    [Fact]
    public async Task AddTracksAsync_250Uris_SendsBatchesOf100And100And50InOrder()
    {
        var uris = Enumerable.Range(0, 250).Select(index => $"spotify:track:track{index:000}").ToList();

        var result = await Client().AddTracksAsync(PlaylistId, uris, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        var batches = AddRequests().Select(SentUris).ToList();
        batches.Select(batch => batch.Count).ShouldBe([100, 100, 50]);
        batches.SelectMany(batch => batch).ShouldBe(uris);
    }

    [Fact]
    public async Task AddTracksAsync_Always_AppendsWithoutAPosition()
    {
        await Client().AddTracksAsync(PlaylistId, ["spotify:track:a"], CancellationToken.None);

        using var body = JsonDocument.Parse(AddRequests().Single().Body!);
        body.RootElement.TryGetProperty("position", out _).ShouldBeFalse();
        SpotifyApiFake.QueryValue(AddRequests().Single(), "position").ShouldBeNull();
    }

    [Fact]
    public async Task AddTracksAsync_RecordedResponse_ReturnsTheSnapshotId()
    {
        var result = await Client().AddTracksAsync(PlaylistId, ["spotify:track:a", "spotify:track:b"], CancellationToken.None);

        result.Value.ShouldBe("fakeSnapshotAfterAdd0000");
    }

    [Fact]
    public async Task AddTracksAsync_SeveralBatches_ReturnsTheLastSnapshotId()
    {
        api.RespondOnce("POST", SpotifyApiFake.PlaylistItemsPath, 201, """{"snapshot_id":"after-first-batch"}""");
        var uris = Enumerable.Range(0, 150).Select(index => $"spotify:track:t{index}").ToList();

        var result = await Client().AddTracksAsync(PlaylistId, uris, CancellationToken.None);

        AddRequests().Count.ShouldBe(2);
        result.Value.ShouldBe("fakeSnapshotAfterAdd0000");
    }

    [Fact]
    public async Task AddTracksAsync_NoUris_Throws()
    {
        await Should.ThrowAsync<ArgumentException>(() => Client().AddTracksAsync(PlaylistId, [], CancellationToken.None));

        AddRequests().ShouldBeEmpty();
    }

    [Fact]
    public async Task AddTracksAsync_PlaylistDeleted_StopsAfterTheFirstBatchAndReturnsNotFound()
    {
        api.Respond("POST", SpotifyApiFake.PlaylistItemsPath, 404, """{"error":{"status":404,"message":"Resource not found"}}""");
        var uris = Enumerable.Range(0, 150).Select(index => $"spotify:track:t{index}").ToList();

        var result = await Client().AddTracksAsync(PlaylistId, uris, CancellationToken.None);

        result.Error.ShouldBe(SpotifyPlaylistError.NotFound);
        AddRequests().Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetTrackUrisAsync_RecordedResponse_ReturnsTheUrisInPlaylistOrder()
    {
        var result = await Client().GetTrackUrisAsync(PlaylistId, CancellationToken.None);

        result.Value.ShouldBe(["spotify:track:5Cmg8c4WWohkaXwIYGL20n", "spotify:track:0UZrcIJLweMCgbnNnZOLwG"]);
    }

    [Fact]
    public async Task GetTrackUrisAsync_Always_AsksOnlyForTheItemUris()
    {
        await Client().GetTrackUrisAsync(PlaylistId, CancellationToken.None);

        var request = ReadRequests().ShouldHaveSingleItem();
        SpotifyApiFake.QueryValue(request, "fields").ShouldBe("next,items(item(uri))");
        SpotifyApiFake.QueryValue(request, "limit").ShouldBe("50");
        SpotifyApiFake.QueryValue(request, "offset").ShouldBe("0");
    }

    [Fact]
    public async Task GetTrackUrisAsync_TwoPages_ReadsBothInOrder()
    {
        api.RespondToItemsPage(0, ItemsPage(Enumerable.Range(0, 50).Select(index => $"spotify:track:p1t{index}"), hasNext: true));
        api.RespondToItemsPage(50, ItemsPage(["spotify:track:p2t0", "spotify:track:p2t1"], hasNext: false));

        var result = await Client().GetTrackUrisAsync(PlaylistId, CancellationToken.None);

        result.Value!.Count.ShouldBe(52);
        result.Value[0].ShouldBe("spotify:track:p1t0");
        result.Value[49].ShouldBe("spotify:track:p1t49");
        result.Value.Skip(50).ShouldBe(["spotify:track:p2t0", "spotify:track:p2t1"]);
        ReadRequests().Select(request => SpotifyApiFake.QueryValue(request, "offset")).ShouldBe(["0", "50"]);
    }

    [Fact]
    public async Task GetTrackUrisAsync_UnavailableLocalAndEpisodeItems_AreLeftOut()
    {
        api.RespondToItemsPage(0, """
            {"items":[
              {"item":{"uri":"spotify:track:kept1"}},
              {"item":null},
              {"item":{"uri":"spotify:local:Artist:Album:Song:215"}},
              {"item":{"uri":"spotify:episode:someEpisode"}},
              {"item":{"uri":"spotify:track:kept2"}}
            ],"next":null}
            """);

        var result = await Client().GetTrackUrisAsync(PlaylistId, CancellationToken.None);

        result.Value.ShouldBe(["spotify:track:kept1", "spotify:track:kept2"]);
    }

    [Theory]
    [InlineData(403, SpotifyPlaylistError.Forbidden)]
    [InlineData(404, SpotifyPlaylistError.NotFound)]
    public async Task GetTrackUrisAsync_ErrorStatus_ReturnsTheOutcome(int status, SpotifyPlaylistError expected)
    {
        api.Respond("GET", SpotifyApiFake.PlaylistItemsPath, status, ErrorJson(status));

        var result = await Client().GetTrackUrisAsync(PlaylistId, CancellationToken.None);

        result.Error.ShouldBe(expected);
    }

    [Theory]
    [InlineData(403, SpotifyPlaylistError.Forbidden)]
    [InlineData(404, SpotifyPlaylistError.NotFound)]
    public async Task AddTracksAsync_ErrorStatus_ReturnsTheOutcome(int status, SpotifyPlaylistError expected)
    {
        api.Respond("POST", SpotifyApiFake.PlaylistItemsPath, status, ErrorJson(status));

        var result = await Client().AddTracksAsync(PlaylistId, ["spotify:track:a"], CancellationToken.None);

        result.Error.ShouldBe(expected);
    }

    [Fact]
    public async Task CreatePlaylistAsync_Forbidden_ReturnsForbidden()
    {
        api.Respond("POST", SpotifyApiFake.CreatePlaylistPath, 403, """{"error":{"status":403,"message":"Insufficient client scope"}}""");

        var result = await Client().CreatePlaylistAsync("name", null, CancellationToken.None);

        result.Error.ShouldBe(SpotifyPlaylistError.Forbidden);
    }

    [Fact]
    public async Task AddTracksAsync_UnexpectedStatus_Throws()
    {
        api.Respond("POST", SpotifyApiFake.PlaylistItemsPath, 400, """{"error":{"status":400,"message":"Invalid base62 id"}}""");

        var error = await Should.ThrowAsync<HttpRequestException>(
            () => Client().AddTracksAsync(PlaylistId, ["spotify:track:bad"], CancellationToken.None));

        error.Message.ShouldContain("Invalid base62 id");
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    public async Task AddTracksAsync_ServerError_IsNotSentTwice(int statusCode)
    {
        // Spotify may have added the batch before the response was lost; sending it again would duplicate it.
        api.Respond("POST", SpotifyApiFake.PlaylistItemsPath, statusCode, ErrorJson(statusCode));

        await Should.ThrowAsync<HttpRequestException>(
            () => Client().AddTracksAsync(PlaylistId, ["spotify:track:a"], CancellationToken.None));

        AddRequests().Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    public async Task CreatePlaylistAsync_ServerError_IsNotSentTwice(int statusCode)
    {
        api.Respond("POST", SpotifyApiFake.CreatePlaylistPath, statusCode, ErrorJson(statusCode));

        await Should.ThrowAsync<HttpRequestException>(
            () => Client().CreatePlaylistAsync("name", null, CancellationToken.None));

        api.RequestsTo(SpotifyApiFake.CreatePlaylistPath).Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetTrackUrisAsync_ServerErrorOnce_RetriesAndSucceeds()
    {
        api.RespondOnce("GET", SpotifyApiFake.PlaylistItemsPath, 500, ErrorJson(500));

        var result = await Client().GetTrackUrisAsync(PlaylistId, CancellationToken.None);

        result.Value.ShouldBe(["spotify:track:5Cmg8c4WWohkaXwIYGL20n", "spotify:track:0UZrcIJLweMCgbnNnZOLwG"]);
        ReadRequests().Count.ShouldBe(2);
    }

    [Fact]
    public async Task AddTracksAsync_RateLimitedOnce_RetriesBecauseNothingWasAdded()
    {
        api.RateLimitOnce("POST", SpotifyApiFake.PlaylistItemsPath, "0");

        var result = await Client().AddTracksAsync(PlaylistId, ["spotify:track:a"], CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        AddRequests().Count.ShouldBe(2);
    }

    [Fact]
    public async Task GetTrackUrisAsync_UnauthorizedOnce_RefreshesOnceAndRetries()
    {
        api.RespondOnce("GET", SpotifyApiFake.PlaylistItemsPath, 401, """{"error":{"status":401,"message":"The access token expired"}}""");

        var result = await Client().GetTrackUrisAsync(PlaylistId, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        ReadRequests().Count.ShouldBe(2);
        // One refresh because nothing was in memory, one after the 401, in that order.
        RefreshRequests().Count.ShouldBe(2);
        api.Requests.Select(request => request.Path).ShouldBe(
            [SpotifyApiFake.TokenPath, SpotifyApiFake.PlaylistItemsPath, SpotifyApiFake.TokenPath, SpotifyApiFake.PlaylistItemsPath]);
    }

    [Fact]
    public async Task GetTrackUrisAsync_UnauthorizedTwice_ThrowsAfterOneRetry()
    {
        api.Respond("GET", SpotifyApiFake.PlaylistItemsPath, 401, """{"error":{"status":401,"message":"Invalid access token"}}""");

        var error = await Should.ThrowAsync<HttpRequestException>(
            () => Client().GetTrackUrisAsync(PlaylistId, CancellationToken.None));

        error.StatusCode.ShouldBe(System.Net.HttpStatusCode.Unauthorized);
        ReadRequests().Count.ShouldBe(2);
    }

    [Fact]
    public async Task CreatePlaylistAsync_NotConnected_ReturnsNotConnectedWithoutCallingSpotify()
    {
        store.Connection = null;

        var result = await Client().CreatePlaylistAsync("name", null, CancellationToken.None);

        result.Error.ShouldBe(SpotifyPlaylistError.NotConnected);
        api.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task CreatePlaylistAsync_RefreshTokenRevoked_ReturnsReconnectRequiredAndForgetsTheConnection()
    {
        api.RespondToRefresh("Errors/invalid-grant.json", 400);

        var result = await Client().CreatePlaylistAsync("name", null, CancellationToken.None);

        result.Error.ShouldBe(SpotifyPlaylistError.ReconnectRequired);
        store.Connection.ShouldBeNull();
        api.RequestsTo(SpotifyApiFake.CreatePlaylistPath).ShouldBeEmpty();
    }

    [Fact]
    public async Task AddTracksAsync_QuotaExceeded_ReturnsRateLimitedWithTheWaitAndDoesNotRetry()
    {
        api.RateLimit("POST", SpotifyApiFake.PlaylistItemsPath, "85992", "Errors/quota-exceeded.json");

        var result = await Client().AddTracksAsync(PlaylistId, ["spotify:track:a"], CancellationToken.None);

        result.Error.ShouldBe(SpotifyPlaylistError.RateLimited);
        result.RetryAfter.ShouldBe(TimeSpan.FromSeconds(85992));
        AddRequests().Count.ShouldBe(1);
    }

    [Fact]
    public async Task GetTrackUrisAsync_DuringAPauseStartedBySearch_ReturnsRateLimitedWithoutCallingSpotify()
    {
        var services = api.CreateServices(timeProvider: new FakeTimeProvider(), connectionStore: store);
        api.RateLimitSearches("85992");
        await services.GetRequiredService<ISpotifyClient>().SearchTracksAsync("query", CancellationToken.None);

        using var scope = services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISpotifyPlaylistClient>()
            .GetTrackUrisAsync(PlaylistId, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        result.Error.ShouldBe(SpotifyPlaylistError.RateLimited);
        result.RetryAfter.ShouldBe(TimeSpan.FromSeconds(85992));
        ReadRequests().ShouldBeEmpty();
    }

    [Fact]
    public async Task GetAccessTokenAsync_RefreshTokenRotated_StoresTheNewOne()
    {
        api.RespondToRefreshWithJson(
            """{"access_token":"a","token_type":"Bearer","expires_in":3600,"scope":"playlist-modify-private","refresh_token":"rotated"}""");
        var authorizedAt = store.Connection!.AuthorizedAt;

        using var scope = api.CreateServices(connectionStore: store).CreateScope();
        await scope.ServiceProvider.GetRequiredService<SpotifyUserTokenService>().GetAccessTokenAsync(CancellationToken.None);

        store.Connection!.RefreshToken.ShouldBe("rotated");
        store.Connection.AuthorizedAt.ShouldBe(authorizedAt);
        SpotifyApiFake.FormFields(RefreshRequests().Single())["refresh_token"].ShouldBe(InMemorySpotifyConnectionStore.RefreshToken);
    }

    private ISpotifyPlaylistClient Client()
    {
        // Scoped, as in the app: resolved from a scope, which lives as long as the test's container.
        var scope = api.CreateServices(connectionStore: store).CreateScope();
        return scope.ServiceProvider.GetRequiredService<ISpotifyPlaylistClient>();
    }

    private List<IRequestMessage> AddRequests() =>
        api.RequestsTo(SpotifyApiFake.PlaylistItemsPath).Where(request => request.Method == "POST").ToList();

    private List<IRequestMessage> ReadRequests() =>
        api.RequestsTo(SpotifyApiFake.PlaylistItemsPath).Where(request => request.Method == "GET").ToList();

    private List<IRequestMessage> RefreshRequests() =>
        api.RequestsTo(SpotifyApiFake.TokenPath).Where(request => request.Body!.Contains("grant_type=refresh_token")).ToList();

    private static List<string> SentUris(IRequestMessage request)
    {
        using var body = JsonDocument.Parse(request.Body!);
        return body.RootElement.GetProperty("uris").EnumerateArray().Select(uri => uri.GetString()!).ToList();
    }

    private static string ErrorJson(int status) =>
        JsonSerializer.Serialize(new { error = new { status, message = "Spotify's message" } });

    private static string ItemsPage(IEnumerable<string> uris, bool hasNext) => JsonSerializer.Serialize(new
    {
        items = uris.Select(uri => new { item = new { uri } }),
        next = hasNext ? "https://api.spotify.com/v1/playlists/x/items?offset=50&limit=50" : null,
    });
}
