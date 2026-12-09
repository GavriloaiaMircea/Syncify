using System.Globalization;
using Syncify.Application.Preview;
using Syncify.Application.Sync;
using Syncify.Application.YouTube;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Api.Endpoints;

/// <summary>Development-only endpoints for checking external integrations against real data.</summary>
internal static class DevEndpoints
{
    public static IEndpointRouteBuilder MapDevEndpoints(this IEndpointRouteBuilder app)
    {
        var dev = app.MapGroup("/dev").WithTags("Dev");

        dev.MapGet("/youtube/playlist", GetYouTubePlaylist)
            .WithSummary("Reads a YouTube playlist from a playlist ID or link, e.g. ?link=PLOp8kZQdZGQs.");

        dev.MapGet("/preview", GetPreview)
            .WithSummary("Matches every video of a YouTube playlist against Spotify and reports the result, e.g. ?link=PLOp8kZQdZGQs.");

        dev.MapPost("/links", LinkPlaylist)
            .WithSummary("Links a YouTube playlist to a new private Spotify playlist, e.g. ?link=PLOp8kZQdZGQs. Linking again returns the existing link.");

        dev.MapPost("/links/{id:guid}/sync", SyncLink)
            .WithSummary("Syncs a link (YouTube → Spotify, add-only) within the request and returns how the run ended.");

        return app;
    }

    private static async Task<IResult> GetYouTubePlaylist(string link, IYouTubeClient youTube, CancellationToken cancellationToken)
    {
        if (!YouTubePlaylistId.TryParse(link, out var playlistId))
        {
            return InvalidLink();
        }

        var result = await youTube.GetPlaylistAsync(playlistId, cancellationToken);
        if (!result.IsSuccess)
        {
            return YouTubeProblem(result.Error.Value);
        }

        var playlist = result.Playlist;
        return Results.Ok(new
        {
            Id = playlist.Id.Value,
            playlist.Title,
            playlist.ChannelTitle,
            VideoCount = playlist.Videos.Count,
            UnavailableCount = playlist.Videos.Count(video => video.Availability != VideoAvailability.Available),
            playlist.Videos,
        });
    }

    private static async Task<IResult> GetPreview(
        string link,
        PlaylistPreviewService previewService,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!YouTubePlaylistId.TryParse(link, out var playlistId))
        {
            return InvalidLink();
        }

        var result = await previewService.PreviewAsync(playlistId, cancellationToken);
        if (result.SpotifyRetryAfter is { } retryAfter)
        {
            response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            return Results.Problem("Spotify is rate limiting searches; try again later.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (!result.IsSuccess)
        {
            return YouTubeProblem(result.YouTubeError!.Value);
        }

        var preview = result.Preview;
        return Results.Ok(new
        {
            Id = preview.Playlist.Id.Value,
            preview.Playlist.Title,
            preview.Playlist.ChannelTitle,
            Summary = new
            {
                Total = preview.Tracks.Count,
                Matched = preview.Count(PreviewStatus.Matched),
                Ambiguous = preview.Count(PreviewStatus.Ambiguous),
                NotFound = preview.Count(PreviewStatus.NotFound),
                Skipped = preview.Count(PreviewStatus.Skipped),
            },
            Tracks = preview.Tracks.Select(track => new
            {
                track.Video.Position,
                track.Video.VideoId,
                VideoTitle = track.Video.Title,
                track.Video.Duration,
                track.Status,
                track.Parsed,
                Confidence = track.Search?.Match is { } match ? Math.Round(match.Confidence, 3) : (double?)null,
                track.Search?.Match?.Reasons,
                Spotify = track.Search?.Track,
                track.Search?.Queries,
            }),
        });
    }

    private static async Task<IResult> LinkPlaylist(
        string link,
        PlaylistLinkService links,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!YouTubePlaylistId.TryParse(link, out var playlistId))
        {
            return InvalidLink();
        }

        var result = await links.LinkAsync(playlistId, cancellationToken);
        return result.Status switch
        {
            LinkPlaylistStatus.Linked => Results.Created($"/dev/links/{result.Link!.Id}", LinkBody(result.Link)),
            LinkPlaylistStatus.AlreadyLinked => Results.Ok(LinkBody(result.Link!)),
            LinkPlaylistStatus.YouTubeFailed => YouTubeProblem(result.YouTubeError!.Value),
            LinkPlaylistStatus.NotConnected => Results.Problem("Connect a Spotify account first.", statusCode: StatusCodes.Status409Conflict),
            LinkPlaylistStatus.ReconnectRequired => Results.Problem("The Spotify login stopped working; log in again.", statusCode: StatusCodes.Status409Conflict),
            LinkPlaylistStatus.SpotifyForbidden => Results.Problem("Spotify refused to create the playlist.", statusCode: StatusCodes.Status403Forbidden),
            LinkPlaylistStatus.RateLimited => SpotifyRateLimited(response, result.RetryAfter!.Value),
            _ => throw new InvalidOperationException($"Unhandled link status {result.Status}."),
        };
    }

    private static async Task<IResult> SyncLink(Guid id, PlaylistSyncService sync, CancellationToken cancellationToken)
    {
        var result = await sync.SyncAsync(id, cancellationToken);
        return result.Status switch
        {
            PlaylistSyncStatus.LinkNotFound => Results.Problem("No such link.", statusCode: StatusCodes.Status404NotFound),
            PlaylistSyncStatus.AlreadyRunning => Results.Problem("A sync of this link is already running.", statusCode: StatusCodes.Status409Conflict),

            // Every other status is how a run ended; the body says which, so it is not an HTTP error.
            _ => Results.Ok(new
            {
                result.Status,
                RetryAfterSeconds = result.RetryAfter is { } wait ? Math.Ceiling(wait.TotalSeconds) : (double?)null,
                result.YouTubeError,
                result.Summary,
            }),
        };
    }

    private static object LinkBody(PlaylistLink link) => new
    {
        link.Id,
        YouTubePlaylistId = link.YouTubePlaylistId.Value,
        link.SpotifyPlaylistId,
        link.SpotifyPlaylistUrl,
        link.CreatedAt,
        SyncedVideos = link.SyncedVideoIds.Count,
        link.LastRun,
    };

    private static IResult SpotifyRateLimited(HttpResponse response, TimeSpan retryAfter)
    {
        response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return Results.Problem("Spotify is rate limiting requests; try again later.", statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static IResult InvalidLink() =>
        Results.Problem("Not a YouTube playlist ID or link.", statusCode: StatusCodes.Status400BadRequest);

    private static IResult YouTubeProblem(YouTubeError error) => error switch
    {
        YouTubeError.NotFound => Results.Problem("The playlist does not exist or is private.", statusCode: StatusCodes.Status404NotFound),
        YouTubeError.NotAccessible => Results.Problem("The playlist's videos cannot be read.", statusCode: StatusCodes.Status403Forbidden),
        YouTubeError.QuotaExceeded => Results.Problem("The YouTube API quota is used up for today.", statusCode: StatusCodes.Status503ServiceUnavailable),
        YouTubeError.Unsupported => Results.Problem("Mixes and YouTube Music radio lists cannot be imported.", statusCode: StatusCodes.Status422UnprocessableEntity),
        _ => throw new InvalidOperationException($"Unhandled YouTube error {error}."),
    };
}
