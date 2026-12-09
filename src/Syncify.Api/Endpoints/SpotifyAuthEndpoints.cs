using Microsoft.Extensions.Options;
using Syncify.Application.Spotify.Login;

namespace Syncify.Api.Endpoints;

/// <summary>Connects the owner's Spotify account: login, Spotify's callback, status and disconnect.</summary>
internal static class SpotifyAuthEndpoints
{
    public static IEndpointRouteBuilder MapSpotifyAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/auth/spotify").WithTags("Spotify login");

        auth.MapGet("/login", Login)
            .WithSummary("Redirects to Spotify to connect the owner's account. Open it in a browser.");

        auth.MapGet("/callback", Callback)
            .WithSummary("Spotify redirects here after the login; redirects on to the dashboard with ?spotify=connected, denied or error.");

        auth.MapGet("/status", Status)
            .WithSummary("Whether a Spotify account is connected, and when its login expires.");

        auth.MapDelete("", Disconnect)
            .WithSummary("Disconnects the Spotify account and deletes everything stored about it.");

        return app;
    }

    private static IResult Login(SpotifyLoginService login) => Results.Redirect(login.StartLogin().ToString());

    private static async Task<IResult> Callback(
        string? code,
        string? state,
        string? error,
        SpotifyLoginService login,
        IOptions<WebOptions> web,
        IHostApplicationLifetime lifetime)
    {
        // Not the request token: the state is used up and the code is single-use, so a browser that gives up must not lose the login.
        var outcome = await login.CompleteLoginAsync(code, state, error, lifetime.ApplicationStopping);
        var flag = outcome switch
        {
            SpotifyLoginOutcome.Connected => "connected",
            SpotifyLoginOutcome.Denied => "denied",
            _ => "error",
        };

        var baseUrl = web.Value.BaseUrl ?? throw new InvalidOperationException("Web:BaseUrl is not configured.");
        return Results.Redirect(new Uri(baseUrl, $"?spotify={flag}").ToString());
    }

    private static async Task<SpotifyConnectionStatus> Status(SpotifyConnectionService connections, CancellationToken cancellationToken) =>
        await connections.GetStatusAsync(cancellationToken);

    private static async Task<IResult> Disconnect(SpotifyConnectionService connections, CancellationToken cancellationToken)
    {
        await connections.DisconnectAsync(cancellationToken);
        return Results.NoContent();
    }
}
