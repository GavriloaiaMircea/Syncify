using Syncify.Application.Sync;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Api.Endpoints;

/// <summary>Links YouTube playlists to Spotify playlists, queues "Sync now" and unlinks.</summary>
internal static class PlaylistEndpoints
{
    public static IEndpointRouteBuilder MapPlaylistEndpoints(this IEndpointRouteBuilder app)
    {
        var playlists = app.MapGroup("/playlists").WithTags("Playlists");

        playlists.MapPost("", Link)
            .WithName("LinkPlaylist")
            .WithSummary("Links a public or unlisted YouTube playlist to a new private Spotify playlist. Linking again returns the existing link. Does not sync.")
            .Produces<PlaylistResponse>(StatusCodes.Status201Created)
            .Produces<PlaylistResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        playlists.MapGet("", List)
            .WithSummary("Every linked playlist, with the state of its sync and its last run.")
            .Produces<IReadOnlyList<PlaylistResponse>>();

        playlists.MapGet("/{id:guid}", Get)
            .WithName(GetRouteName)
            .WithSummary("One linked playlist, with the state of its sync and its last run.")
            .Produces<PlaylistResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        playlists.MapPost("/{id:guid}/sync", SyncNow)
            .WithSummary("Sync now: queues a sync (YouTube → Spotify, add-only) that runs in the background. Poll the link to see it finish.")
            .Produces<PlaylistResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        playlists.MapDelete("/{id:guid}", Unlink)
            .WithSummary("Unlinks the playlist: stops its sync and deletes the link and its sync data. The Spotify playlist is not deleted; it stays in the Spotify account.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private const string GetRouteName = "GetPlaylist";

    private static async Task<IResult> Link(
        LinkPlaylistRequest? request,
        PlaylistLinkService links,
        SyncQueue queue,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!YouTubePlaylistId.TryParse(request?.YouTubeLink, out var playlistId))
        {
            return Problems.InvalidYouTubeLink();
        }

        var result = await links.LinkAsync(playlistId, cancellationToken);
        switch (result.Status)
        {
            case LinkPlaylistStatus.Linked:
                return Results.CreatedAtRoute(GetRouteName, new { id = result.Link!.Id }, Body(result.Link, queue));
            case LinkPlaylistStatus.AlreadyLinked:
                return Results.Ok(Body(result.Link!, queue));
            case LinkPlaylistStatus.YouTubeFailed:
                return Problems.YouTube(result.YouTubeError!.Value);
            case LinkPlaylistStatus.NotConnected:
                return Problems.NotConnected();
            case LinkPlaylistStatus.ReconnectRequired:
                return Problems.ReconnectRequired();
            case LinkPlaylistStatus.SpotifyForbidden:
                return Results.Problem(
                    "Spotify refused to create the playlist, e.g. because the account may not use this app.",
                    statusCode: StatusCodes.Status403Forbidden,
                    title: "Spotify refused");
            case LinkPlaylistStatus.RateLimited:
                // 503, not 429: Spotify is limiting Syncify, the caller did nothing wrong.
                Problems.SetRetryAfter(response, result.RetryAfter!.Value);
                return Results.Problem(
                    "Spotify is rate limiting requests; try again later.",
                    statusCode: StatusCodes.Status503ServiceUnavailable,
                    title: "Spotify rate limited");
            default:
                throw new InvalidOperationException($"Unhandled link status {result.Status}.");
        }
    }

    private static async Task<IReadOnlyList<PlaylistResponse>> List(PlaylistLinkQueries queries, CancellationToken cancellationToken) =>
        [.. (await queries.ListAsync(cancellationToken)).Select(PlaylistResponse.From)];

    private static async Task<IResult> Get(Guid id, PlaylistLinkQueries queries, CancellationToken cancellationToken) =>
        await queries.GetAsync(id, cancellationToken) is { } view
            ? Results.Ok(PlaylistResponse.From(view))
            : Problems.LinkNotFound();

    private static async Task<IResult> SyncNow(
        Guid id,
        SyncNowService syncNow,
        PlaylistLinkQueries queries,
        TimeProvider timeProvider,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        var result = await syncNow.RequestAsync(id, cancellationToken);
        switch (result.Status)
        {
            case SyncNowStatus.Queued:
                var view = await queries.GetAsync(id, cancellationToken);
                return view is null
                    ? Problems.LinkNotFound()
                    : Results.AcceptedAtRoute(GetRouteName, new { id }, PlaylistResponse.From(view));
            case SyncNowStatus.LinkNotFound:
                return Problems.LinkNotFound();
            case SyncNowStatus.NotConnected:
                return Problems.NotConnected();
            case SyncNowStatus.AlreadyQueued:
                return Results.Problem("A sync of this playlist is already queued.", statusCode: StatusCodes.Status409Conflict, title: "Sync already queued");
            case SyncNowStatus.AlreadyRunning:
                return Results.Problem("A sync of this playlist is already running.", statusCode: StatusCodes.Status409Conflict, title: "Sync already running");
            case SyncNowStatus.RetryLater:
                var retryNotBefore = result.RetryNotBefore!.Value;
                Problems.SetRetryAfter(response, retryNotBefore - timeProvider.GetUtcNow());
                return Results.Problem(
                    $"Spotify rate limited the last sync; try again after {retryNotBefore:O}.",
                    statusCode: StatusCodes.Status429TooManyRequests,
                    title: "Sync not allowed yet",
                    extensions: new Dictionary<string, object?> { ["retryNotBefore"] = retryNotBefore });
            default:
                throw new InvalidOperationException($"Unhandled sync-now status {result.Status}.");
        }
    }

    private static async Task<IResult> Unlink(Guid id, PlaylistUnlinkService unlink, CancellationToken cancellationToken) =>
        await unlink.UnlinkAsync(id, cancellationToken) ? Results.NoContent() : Problems.LinkNotFound();

    private static PlaylistResponse Body(PlaylistLink link, SyncQueue queue) =>
        PlaylistResponse.From(new PlaylistLinkView(link, queue.GetState(link.Id)));
}
