using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Syncify.Api.Tests.Spotify;

/// <summary>A WireMock Spotify that answers the login's code exchange and <c>GET /me</c> with recorded responses.</summary>
internal sealed class SpotifyFake : IDisposable
{
    public const string ClientId = "test-client-id";
    public const string TokenPath = "/accounts/api/token";
    public const string MePath = "/v1/me";

    private readonly WireMockServer server = WireMockServer.Start();

    public SpotifyFake()
    {
        server.Given(CodeExchange()).AtPriority(10).RespondWith(Json(200, "user-token.json"));
        server.Given(Request.Create().WithPath(MePath).UsingGet()).AtPriority(10).RespondWith(Json(200, "me.json"));
    }

    public string Url => server.Url!;

    public int RequestCount(string path) => server.LogEntries.Count(entry => entry.RequestMessage!.Path == path);

    public void RejectCodes() =>
        server.Given(CodeExchange()).AtPriority(1).RespondWith(Json(400, "Errors/invalid-grant.json"));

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
