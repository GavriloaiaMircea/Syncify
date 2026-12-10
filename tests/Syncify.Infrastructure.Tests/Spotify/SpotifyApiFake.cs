using System.Web;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Syncify.Application;
using Syncify.Application.Spotify;
using WireMock;
using WireMock.Matchers;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace Syncify.Infrastructure.Tests.Spotify;

/// <summary>A WireMock stand-in for the Spotify accounts service and Web API that serves the synthetic responses in <c>Fixtures/</c>.</summary>
internal sealed class SpotifyApiFake : IDisposable
{
    public const string ClientId = "test-client-id";
    public const string ClientSecret = "test-client-secret";
    public const string AccessToken = "test-access-token";
    public const string TokenPath = "/accounts/api/token";
    public const string SearchPath = "/v1/search";
    public const string MePath = "/v1/me";
    public const string UserAccessToken = "fake-user-access-token";
    public const string UserRefreshToken = "fake-user-refresh-token";
    public const string RedirectUri = "http://127.0.0.1:5050/auth/spotify/callback";
    public const string RefreshedAccessToken = "fake-refreshed-access-token";
    public const string CreatePlaylistPath = "/v1/me/playlists";
    public const string PlaylistId = "fakePlaylistId00000001";
    public const string PlaylistItemsPath = $"/v1/playlists/{PlaylistId}/items";

    // Lower wins, so a test can replace the default answer.
    private const int OverridePriority = 1;
    private const int DefaultPriority = 10;

    private readonly WireMockServer server = WireMockServer.Start();
    private readonly List<ServiceProvider> providers = [];

    public SpotifyApiFake()
    {
        server.Given(Request.Create().WithPath(TokenPath).UsingPost())
            .AtPriority(DefaultPriority)
            .RespondWith(JsonResponse(200).WithBody(Fixture("token.json")));

        // Same path as the app token; the grant type in the form tells them apart.
        server.Given(CodeExchangeRequest())
            .AtPriority(DefaultPriority - 1)
            .RespondWith(JsonResponse(200).WithBody(Fixture("user-token.json")));

        server.Given(RefreshRequest())
            .AtPriority(DefaultPriority - 1)
            .RespondWith(JsonResponse(200).WithBody(Fixture("user-token-refresh.json")));

        server.Given(Request.Create().WithPath(MePath).UsingGet())
            .AtPriority(DefaultPriority)
            .RespondWith(JsonResponse(200).WithBody(Fixture("me.json")));

        server.Given(Request.Create().WithPath(CreatePlaylistPath).UsingPost())
            .AtPriority(DefaultPriority)
            .RespondWith(JsonResponse(201).WithBody(Fixture("Playlists/create.json")));

        server.Given(Request.Create().WithPath(PlaylistItemsPath).UsingPost())
            .AtPriority(DefaultPriority)
            .RespondWith(JsonResponse(201).WithBody(Fixture("Playlists/add-items.json")));

        server.Given(Request.Create().WithPath(PlaylistItemsPath).UsingGet())
            .AtPriority(DefaultPriority)
            .RespondWith(JsonResponse(200).WithBody(Fixture("Playlists/items.json")));

        server.Given(Request.Create().WithPath(SearchPath).UsingGet())
            .AtPriority(DefaultPriority)
            .RespondWith(JsonResponse(200).WithBody(Fixture("search-free-text.json")));
    }

    public IReadOnlyList<IRequestMessage> Requests => server.LogEntries.Select(entry => entry.RequestMessage!).ToList();

    public IReadOnlyList<IRequestMessage> RequestsTo(string path) => Requests.Where(request => request.Path == path).ToList();

    public ISpotifyClient CreateClient(
        string? clientId = ClientId,
        string? market = null,
        TimeProvider? timeProvider = null,
        TimeSpan? maxRateLimitWait = null,
        double maxRequestsPerSecond = 1000) =>
        CreateServices(clientId, market, timeProvider, maxRateLimitWait, maxRequestsPerSecond).GetRequiredService<ISpotifyClient>();

    /// <summary>
    /// A container like the app's; clients resolved from the same one share the token and the request gate.
    /// Pacing defaults to 1000 requests per second so tests that do not check it stay fast.
    /// </summary>
    public IServiceProvider CreateServices(
        string? clientId = ClientId,
        string? market = null,
        TimeProvider? timeProvider = null,
        TimeSpan? maxRateLimitWait = null,
        double maxRequestsPerSecond = 1000,
        ISpotifyConnectionStore? connectionStore = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Spotify:ClientId"] = clientId,
            ["Spotify:ClientSecret"] = ClientSecret,
            ["Spotify:AccountsBaseAddress"] = server.Url + "/accounts/",
            ["Spotify:ApiBaseAddress"] = server.Url + "/v1/",
            ["Spotify:Market"] = market,
            ["Spotify:MaxRequestsPerSecond"] = maxRequestsPerSecond.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        // A null value would bind as TimeSpan.Zero instead of leaving the default.
        if (maxRateLimitWait is { } wait)
        {
            settings["Spotify:MaxRateLimitWait"] = wait.ToString();
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration);

        if (timeProvider is not null)
        {
            services.AddSingleton(timeProvider);
        }

        services.AddApplication();
        services.AddInfrastructure();

        // The playlist tests need a connected account but no database.
        if (connectionStore is not null)
        {
            services.AddSingleton(connectionStore);
        }

        // Keep the real retry policy but without the backoff, so retry tests take milliseconds.
        services.ConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.Delay = TimeSpan.Zero);

        var provider = services.BuildServiceProvider();
        providers.Add(provider);

        return provider;
    }

    public void RespondToSearch(string fixture, int statusCode = 200) =>
        server.Given(Request.Create().WithPath(SearchPath).UsingGet())
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(Fixture(fixture)));

    public void RespondToSearchWithJson(string json) =>
        server.Given(Request.Create().WithPath(SearchPath).UsingGet())
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(200).WithBody(json));

    public void RespondToToken(string fixture, int statusCode) =>
        server.Given(Request.Create().WithPath(TokenPath).UsingPost())
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(Fixture(fixture)));

    /// <summary>
    /// Answers every search with 429 and the given Retry-After header, or none when null, and the body of
    /// <paramref name="fixture"/>, or none when null.
    /// </summary>
    public void RateLimitSearches(string? retryAfter, string? fixture = null) =>
        server.Given(Request.Create().WithPath(SearchPath).UsingGet())
            .AtPriority(OverridePriority)
            .RespondWith(RateLimitResponse(retryAfter, fixture));

    /// <summary>Answers the first search with 429 (and the body of <paramref name="fixture"/> if given), later searches as before.</summary>
    public void RateLimitFirstSearch(string retryAfter, string? fixture = null) =>
        server.Given(Request.Create().WithPath(SearchPath).UsingGet())
            .InScenario("search rate limited once")
            .WillSetStateTo("recovered")
            .AtPriority(OverridePriority)
            .RespondWith(RateLimitResponse(retryAfter, fixture));

    public void RespondToSearchWithStatus(int statusCode) =>
        server.Given(Request.Create().WithPath(SearchPath).UsingGet())
            .AtPriority(OverridePriority)
            .RespondWith(Response.Create().WithStatusCode(statusCode));

    public void FailFirstSearch(int statusCode) =>
        server.Given(Request.Create().WithPath(SearchPath).UsingGet())
            .InScenario("search fails once")
            .WillSetStateTo("recovered")
            .AtPriority(OverridePriority)
            .RespondWith(Response.Create().WithStatusCode(statusCode));

    public void RespondToCodeExchange(string fixture, int statusCode) =>
        server.Given(CodeExchangeRequest())
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(Fixture(fixture)));

    public void RespondToCodeExchangeWithJson(string json, int statusCode = 200) =>
        server.Given(CodeExchangeRequest())
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(json));

    public void RespondToMeWithJson(string json, int statusCode = 200) =>
        server.Given(Request.Create().WithPath(MePath).UsingGet())
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(json));

    public void RateLimitMe(string retryAfter, string? fixture = null) =>
        server.Given(Request.Create().WithPath(MePath).UsingGet())
            .AtPriority(OverridePriority)
            .RespondWith(RateLimitResponse(retryAfter, fixture));

    /// <summary>Answers the first <c>GET /me</c> with a 429, later ones as before.</summary>
    public void RateLimitFirstMe(string retryAfter) =>
        server.Given(Request.Create().WithPath(MePath).UsingGet())
            .InScenario("me rate limited once")
            .WillSetStateTo("recovered")
            .AtPriority(OverridePriority)
            .RespondWith(RateLimitResponse(retryAfter, null));

    public void RespondToRefresh(string fixture, int statusCode) =>
        server.Given(RefreshRequest())
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(Fixture(fixture)));

    public void RespondToRefreshWithJson(string json, int statusCode = 200) =>
        server.Given(RefreshRequest())
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(json));

    public void RateLimitRefresh(string retryAfter) =>
        server.Given(RefreshRequest())
            .AtPriority(OverridePriority)
            .RespondWith(RateLimitResponse(retryAfter, "Errors/rate-limited.json"));

    /// <summary>Answers <paramref name="method"/> requests to <paramref name="path"/> with this status and JSON body.</summary>
    public void Respond(string method, string path, int statusCode, string json) =>
        server.Given(Request.Create().WithPath(path).UsingMethod(method))
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(json));

    /// <summary>Like <see cref="Respond"/>, but only for the first such request; later ones get the default answer.</summary>
    public void RespondOnce(string method, string path, int statusCode, string json) =>
        server.Given(Request.Create().WithPath(path).UsingMethod(method))
            .InScenario($"{method} {path} answered once")
            .WillSetStateTo("done")
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(statusCode).WithBody(json));

    /// <summary>Answers a <c>GET</c> of the playlist's items at this offset.</summary>
    public void RespondToItemsPage(int offset, string json) =>
        server.Given(Request.Create().WithPath(PlaylistItemsPath).UsingGet().WithParam("offset", offset.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .AtPriority(OverridePriority)
            .RespondWith(JsonResponse(200).WithBody(json));

    /// <summary>Answers the first such request with 429 and this Retry-After, later ones with the default answer.</summary>
    public void RateLimitOnce(string method, string path, string retryAfter) =>
        server.Given(Request.Create().WithPath(path).UsingMethod(method))
            .InScenario($"{method} {path} rate limited once")
            .WillSetStateTo("done")
            .AtPriority(OverridePriority)
            .RespondWith(RateLimitResponse(retryAfter, "Errors/rate-limited.json"));

    public void RateLimit(string method, string path, string retryAfter, string fixture) =>
        server.Given(Request.Create().WithPath(path).UsingMethod(method))
            .AtPriority(OverridePriority)
            .RespondWith(RateLimitResponse(retryAfter, fixture));

    public static IReadOnlyDictionary<string, string> FormFields(IRequestMessage request) =>
        HttpUtility.ParseQueryString(request.Body ?? "").AllKeys
            .Select(key => (key!, HttpUtility.ParseQueryString(request.Body!)[key]!))
            .ToDictionary(field => field.Item1, field => field.Item2);

    public static string? QueryValue(IRequestMessage request, string name) =>
        HttpUtility.ParseQueryString(new Uri(request.AbsoluteUrl).Query)[name];

    public static string? Header(IRequestMessage request, string name) =>
        request.Headers?.FirstOrDefault(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault();

    public static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Spotify", "Fixtures", name));

    public void Dispose()
    {
        providers.ForEach(provider => provider.Dispose());
        server.Stop();
        server.Dispose();
    }

    private static IRequestBuilder CodeExchangeRequest() =>
        Request.Create().WithPath(TokenPath).UsingPost().WithBody(new WildcardMatcher("*grant_type=authorization_code*"));

    private static IRequestBuilder RefreshRequest() =>
        Request.Create().WithPath(TokenPath).UsingPost().WithBody(new WildcardMatcher("*grant_type=refresh_token*"));

    private static IResponseBuilder RateLimitResponse(string? retryAfter, string? fixture)
    {
        var response = fixture is null ? Response.Create().WithStatusCode(429) : JsonResponse(429).WithBody(Fixture(fixture));
        return retryAfter is null ? response : response.WithHeader("Retry-After", retryAfter);
    }

    private static IResponseBuilder JsonResponse(int statusCode) =>
        Response.Create().WithStatusCode(statusCode).WithHeader("Content-Type", "application/json; charset=utf-8");
}
