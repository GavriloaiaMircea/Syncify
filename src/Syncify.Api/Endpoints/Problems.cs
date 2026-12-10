using System.Globalization;
using Syncify.Application.YouTube;

namespace Syncify.Api.Endpoints;

/// <summary>ProblemDetails responses shared by the endpoints.</summary>
internal static class Problems
{
    public static IResult InvalidYouTubeLink() =>
        Results.Problem("Not a YouTube playlist ID or link.", statusCode: StatusCodes.Status400BadRequest, title: "Invalid YouTube link");

    public static IResult YouTube(YouTubeError error) => error switch
    {
        YouTubeError.NotFound => Results.Problem(
            "The YouTube playlist does not exist or is private. Syncify reads YouTube without a Google login, so the playlist must be public or unlisted.",
            statusCode: StatusCodes.Status404NotFound,
            title: "YouTube playlist not found or private"),
        YouTubeError.NotAccessible => Results.Problem(
            "The playlist's videos cannot be read.", statusCode: StatusCodes.Status403Forbidden, title: "YouTube playlist not readable"),
        YouTubeError.QuotaExceeded => Results.Problem(
            "The YouTube API quota is used up for today.", statusCode: StatusCodes.Status503ServiceUnavailable, title: "YouTube quota exceeded"),
        YouTubeError.Unsupported => Results.Problem(
            "Mixes and YouTube Music radio lists cannot be imported.", statusCode: StatusCodes.Status422UnprocessableEntity, title: "Unsupported YouTube playlist"),
        _ => throw new InvalidOperationException($"Unhandled YouTube error {error}."),
    };

    public static IResult NotConnected() =>
        Results.Problem("Connect a Spotify account first.", statusCode: StatusCodes.Status409Conflict, title: "Spotify not connected");

    public static IResult ReconnectRequired() =>
        Results.Problem("The Spotify login stopped working; log in again.", statusCode: StatusCodes.Status409Conflict, title: "Spotify reconnect required");

    public static IResult LinkNotFound() =>
        Results.Problem("No linked playlist has this ID.", statusCode: StatusCodes.Status404NotFound, title: "Link not found");

    /// <summary>Sets <c>Retry-After</c> to <paramref name="wait"/> in whole seconds, at least one.</summary>
    public static void SetRetryAfter(HttpResponse response, TimeSpan wait) =>
        response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
}
