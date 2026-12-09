using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Syncify.Application.Spotify;
using Syncify.Application.Spotify.Login;
using Syncify.Application.YouTube;
using Syncify.Infrastructure.Persistence;
using Syncify.Infrastructure.Spotify;
using Syncify.Infrastructure.YouTube;

namespace Syncify.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Syncify";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);

        AddPersistence(services);
        AddYouTube(services);
        AddSpotify(services);

        return services;
    }

    private static void AddPersistence(IServiceCollection services)
    {
        services.AddDbContext<SyncifyDbContext>((provider, options) =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{ConnectionStringName}' is not configured.");
            options.UseNpgsql(connectionString);
        });

        services.AddDataProtection()
            .SetApplicationName("Syncify")
            .PersistKeysToDbContext<SyncifyDbContext>();

        services.AddScoped<ISpotifyConnectionStore, SpotifyConnectionStore>();
    }

    private static void AddYouTube(IServiceCollection services)
    {
        // Not validated on start: the API should still boot (health checks, docs) on a machine without a key.
        services.AddOptions<YouTubeOptions>()
            .BindConfiguration(YouTubeOptions.SectionName)
            .ValidateDataAnnotations();

        services.AddHttpClient<IYouTubeClient, YouTubeClient>((provider, http) =>
        {
            var options = provider.GetRequiredService<IOptions<YouTubeOptions>>().Value;
            http.BaseAddress = options.BaseAddress;
            http.DefaultRequestHeaders.Add("X-Goog-Api-Key", options.ApiKey);
        })
        // Google APIs return occasional 5xx "backendError"; one failed page must not fail a scheduled sync.
        // Errors with a meaning (400, 403 quota, 404) are not retried.
        .AddStandardResilienceHandler();
    }

    private static void AddSpotify(IServiceCollection services)
    {
        // Like YouTube, not validated on start.
        services.AddOptions<SpotifyOptions>()
            .BindConfiguration(SpotifyOptions.SectionName)
            .ValidateDataAnnotations();

        services.AddSingleton<SpotifyAppTokenProvider>();
        services.AddSingleton<SpotifyRequestGate>();
        services.AddTransient<SpotifyRateLimitHandler>();
        services.AddTransient<SpotifyAppAuthenticationHandler>();

        services.AddHttpClient(SpotifyAppTokenProvider.HttpClientName, (provider, http) =>
            http.BaseAddress = provider.GetRequiredService<IOptions<SpotifyOptions>>().Value.AccountsBaseAddress)
            .AddStandardResilienceHandler();

        services.AddHttpClient<ISpotifyClient, SpotifyClient>((provider, http) =>
            http.BaseAddress = provider.GetRequiredService<IOptions<SpotifyOptions>>().Value.ApiBaseAddress)
            // Both outside the resilience handler: its attempt timeout would cut a rate-limit wait short, and retries
            // reuse the token instead of asking for one each time. Its rare 5xx retries go unpaced.
            .AddHttpMessageHandler<SpotifyRateLimitHandler>()
            .AddHttpMessageHandler<SpotifyAppAuthenticationHandler>()
            .AddStandardResilienceHandler(LeaveRateLimitsToTheClient);

        services.AddSingleton<SpotifyUserAccessToken>();
        services.AddSingleton<ISpotifyUserAccessToken>(provider => provider.GetRequiredService<SpotifyUserAccessToken>());
        services.AddTransient<ISpotifyLoginClient, SpotifyLoginClient>();

        // Same pipeline as the search client, minus the app token: these requests carry the user's token.
        services.AddHttpClient(SpotifyLoginClient.UserApiHttpClientName, (provider, http) =>
            http.BaseAddress = provider.GetRequiredService<IOptions<SpotifyOptions>>().Value.ApiBaseAddress)
            .AddHttpMessageHandler<SpotifyRateLimitHandler>()
            .AddStandardResilienceHandler(LeaveRateLimitsToTheClient);
    }

    // The clients handle 429 themselves: they wait out a short Retry-After and report a long one as a result. Retrying
    // here would sleep through long waits, and counting 429s would open the breaker.
    private static void LeaveRateLimitsToTheClient(HttpStandardResilienceOptions options)
    {
        options.Retry.ShouldHandle = args => ValueTask.FromResult(IsTransientExceptRateLimit(args.Outcome));
        options.CircuitBreaker.ShouldHandle = args => ValueTask.FromResult(IsTransientExceptRateLimit(args.Outcome));
    }

    private static bool IsTransientExceptRateLimit(Outcome<HttpResponseMessage> outcome) =>
        outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests && HttpClientResiliencePredicates.IsTransient(outcome);
}
