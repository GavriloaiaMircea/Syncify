using Microsoft.Extensions.DependencyInjection;
using Syncify.Application.Preview;
using Syncify.Application.Spotify;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Sync;

namespace Syncify.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddTransient<SpotifyTrackFinder>();
        services.AddTransient<VideoTrackSearch>();
        services.AddTransient<PlaylistPreviewService>();
        services.AddSingleton<PendingSpotifyLogins>();
        services.AddScoped<SpotifyLoginService>();
        services.AddScoped<SpotifyConnectionService>();
        services.AddSingleton<SpotifyUserAccessToken>();
        services.AddScoped<SpotifyStoredConnection>();
        services.AddScoped<SpotifyUserTokenService>();
        services.AddSingleton<SyncLeases>();
        services.AddScoped<PlaylistLinkService>();
        services.AddScoped<PlaylistSyncService>();

        return services;
    }
}
