using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Syncify.Api.Tests.Spotify;

/// <summary>
/// A WireMock Spotify that answers the login's code exchange, <c>GET /me</c> and the playlist calls (create, read, add)
/// with the synthetic fixture responses.
/// </summary>
internal sealed class SpotifyFake : IDisposable
{
    public const string ClientId = "test-client-id";
    public const string TokenPath = "/accounts/api/token";
    public const string MePath = "/v1/me";
    public const string CreatePlaylistPath = "/v1/me/playlists";

    /// <summary>The playlist ID in the create response fixture.</summary>
    public const string PlaylistId = "fakePlaylistId00000001";

    public const string PlaylistItemsPath = $"/v1/playlists/{PlaylistId}/items";

    private readonly WireMockServer server = WireMockServer.Start();

    public SpotifyFake()
    {
        server.Given(CodeExchange()).AtPriority(10).RespondWith(Json(200, "user-token.json"));
        server.Given(Request.Create().WithPath(MePath).UsingGet()).AtPriority(10).RespondWith(Json(200, "me.json"));
        server.Given(Request.Create().WithPath(CreatePlaylistPath).UsingPost()).AtPriority(10).RespondWith(Json(201, "Playlists/create.json"));
        server.Given(Request.Create().WithPath(PlaylistItemsPath).UsingPost()).AtPriority(10).RespondWith(Json(201, "Playlists/add-items.json"));
        server.Given(Request.Create().WithPath(PlaylistItemsPath).UsingGet()).AtPriority(10).RespondWith(Json(200, "Playlists/items.json"));
    }

    public string Url => server.Url!;

    public int RequestCount(string path) => server.LogEntries.Count(entry => entry.RequestMessage!.Path == path);

    /// <summary>The bodies of the requests sent to <paramref name="path"/> with <paramref name="method"/>, in order.</summary>
    public IReadOnlyList<string> RequestBodies(string path, string method) =>
        [.. server.LogEntries
            .Select(entry => entry.RequestMessage!)
            .Where(request => request.Path == path && request.Method == method)
            .Select(request => request.Body ?? "")];

    public void RejectCodes() =>
        server.Given(CodeExchange()).AtPriority(1).RespondWith(Json(400, "Errors/invalid-grant.json"));

    /// <summary>Answers every read of the playlist with 404, as Spotify does for a playlist that no longer exists.</summary>
    public void DeletePlaylist() =>
        server.Given(Request.Create().WithPath(PlaylistItemsPath).UsingGet()).AtPriority(1).RespondWith(Response.Create()
            .WithStatusCode(404)
            .WithHeader("Content-Type", "application/json; charset=utf-8")
            .WithBody("""{"error":{"status":404,"message":"Resource not found"}}"""));

    /// <summary>Answers playlist creation with 403, as Spotify does for an account that may not use the app.</summary>
    public void ForbidPlaylistCreation() =>
        server.Given(Request.Create().WithPath(CreatePlaylistPath).UsingPost()).AtPriority(1).RespondWith(Response.Create()
            .WithStatusCode(403)
            .WithHeader("Content-Type", "application/json; charset=utf-8")
            .WithBody("""{"error":{"status":403,"message":"Forbidden"}}"""));

    /// <summary>Answers playlist creation with a quota 429 that asks to wait a day; the client never retries those.</summary>
    public void RateLimitPlaylistCreation() =>
        server.Given(Request.Create().WithPath(CreatePlaylistPath).UsingPost()).AtPriority(1).RespondWith(Response.Create()
            .WithStatusCode(429)
            .WithHeader("Content-Type", "application/json; charset=utf-8")
            .WithHeader("Retry-After", "86400")
            .WithBody(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Spotify", "Fixtures", "Errors", "quota-exceeded.json"))));

    /// <summary>
    /// Holds every code exchange open until the returned release is called, and signals when one has arrived, so a
    /// test can act while the exchange is in flight.
    /// </summary>
    public (Task Arrived, Action Release) HoldCodeExchanges()
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var body = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Spotify", "Fixtures", "user-token.json"));

        server.Given(CodeExchange()).AtPriority(1).RespondWith(Response.Create()
            .WithStatusCode(200)
            .WithHeader("Content-Type", "application/json; charset=utf-8")
            .WithBody(async _ =>
            {
                arrived.TrySetResult();
                await release.Task;
                return body;
            }));

        return (arrived.Task, () => release.TrySetResult());
    }

    public void Dispose()
    {
        server.Stop();
        server.Dispose();
    }

    private static IRequestBuilder CodeExchange() =>
        Request.Create().WithPath(TokenPath).UsingPost().WithBody(new WildcardMatcher("*grant_type=authorization_code*"));

    private static IResponseBuilder Json(int statusCode, string fixture) =>
        Response.Create()
            .WithStatusCode(statusCode)
            .WithHeader("Content-Type", "application/json; charset=utf-8")
            .WithBody(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Spotify", "Fixtures", fixture)));
}
