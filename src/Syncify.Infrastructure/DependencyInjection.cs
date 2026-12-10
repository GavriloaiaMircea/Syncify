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
using Syncify.Application.Spotify.Playlists;
using Syncify.Application.Sync;
using Syncify.Application.YouTube;
using Syncify.Infrastructure.Persistence;
using Syncify.Infrastructure.Spotify;
using Syncify.Infrastructure.Sync;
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
        services.AddHostedService<SyncWorker>();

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
        services.AddScoped<IPlaylistSyncStore, PlaylistSyncStore>();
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

        // App tokens only: asking again after a lost response just issues another app token, so retries stay on.
        services.AddHttpClient(SpotifyAppTokenProvider.HttpClientName, (provider, http) =>
            http.BaseAddress = provider.GetRequiredService<IOptions<SpotifyOptions>>().Value.AccountsBaseAddress)
            .AddStandardResilienceHandler();

        // The code exchange and the user-token refresh: neither may be sent twice. The code is single-use, and a
        // refresh whose lost response rotated the refresh token would be retried with the old one, get invalid_grant
        // and delete the connection.
        services.AddHttpClient(SpotifyLoginClient.UserAccountsHttpClientName, (provider, http) =>
            http.BaseAddress = provider.GetRequiredService<IOptions<SpotifyOptions>>().Value.AccountsBaseAddress)
            .AddStandardResilienceHandler(options => options.Retry.DisableForUnsafeHttpMethods());

        services.AddHttpClient<ISpotifyClient, SpotifyClient>((provider, http) =>
            http.BaseAddress = provider.GetRequiredService<IOptions<SpotifyOptions>>().Value.ApiBaseAddress)
            // Both outside the resilience handler: its attempt timeout would cut a rate-limit wait short, and retries
            // reuse the token instead of asking for one each time. Its rare 5xx retries go unpaced.
            .AddHttpMessageHandler<SpotifyRateLimitHandler>()
            .AddHttpMessageHandler<SpotifyAppAuthenticationHandler>()
            .AddStandardResilienceHandler(LeaveRateLimitsToTheClient);

        services.AddTransient<ISpotifyLoginClient, SpotifyLoginClient>();
        services.AddScoped<ISpotifyPlaylistClient, SpotifyPlaylistClient>();

        // Same pipeline as the search client, minus the app token: these requests carry the user's token. POSTs are
        // not retried: if Spotify applied an add or a create but the response was lost, a retry would add the tracks
        // twice or make a second playlist. A 429 is still retried by SpotifyRateLimitRetries: it was not applied.
        services.AddHttpClient(SpotifyLoginClient.UserApiHttpClientName, (provider, http) =>
            http.BaseAddress = provider.GetRequiredService<IOptions<SpotifyOptions>>().Value.ApiBaseAddress)
            .AddHttpMessageHandler<SpotifyRateLimitHandler>()
            .AddStandardResilienceHandler(options =>
            {
                LeaveRateLimitsToTheClient(options);
                // After LeaveRateLimitsToTheClient: it wraps the ShouldHandle set there.
                options.Retry.DisableForUnsafeHttpMethods();
            });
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
