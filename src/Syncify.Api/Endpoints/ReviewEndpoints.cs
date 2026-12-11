using System.Text.RegularExpressions;
using Syncify.Application.Review;
using Syncify.Domain.Sync;

namespace Syncify.Api.Endpoints;

/// <summary>Lists the videos the matcher was not sure about and records the owner's answer.</summary>
internal static partial class ReviewEndpoints
{
    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        var review = app.MapGroup("/review").WithTags("Review");

        review.MapGet("", List)
            .WithSummary("Every video awaiting review: the YouTube video next to the best Spotify candidate, ordered by linked playlist and position.")
            .Produces<IReadOnlyList<ReviewResponse>>();

        review.MapPost("/{videoId}/accept", Accept)
            .WithSummary("Accepts the candidate: the next sync of each linked playlist that contains the video adds the track.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        review.MapPost("/{videoId}/reject", Reject)
            .WithSummary("Rejects the candidate: the video counts as not found and is never searched again.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IReadOnlyList<ReviewResponse>> List(ReviewService reviews, CancellationToken cancellationToken) =>
        [.. (await reviews.ListAsync(cancellationToken)).Select(ReviewResponse.From)];

    private static Task<IResult> Accept(string videoId, ReviewService reviews, CancellationToken cancellationToken) =>
        ResolveAsync(videoId, ReviewAnswer.Accept, reviews, cancellationToken);

    private static Task<IResult> Reject(string videoId, ReviewService reviews, CancellationToken cancellationToken) =>
        ResolveAsync(videoId, ReviewAnswer.Reject, reviews, cancellationToken);

    private static async Task<IResult> ResolveAsync(string videoId, ReviewAnswer answer, ReviewService reviews, CancellationToken cancellationToken)
    {
        if (!VideoId().IsMatch(videoId))
        {
            return Results.Problem("Not a YouTube video ID.", statusCode: StatusCodes.Status400BadRequest, title: "Invalid video ID");
        }

        return await reviews.ResolveAsync(videoId, answer, cancellationToken)
            ? Results.NoContent()
            : Results.Problem(
                "No video with this ID is awaiting review; it may have been resolved already.",
                statusCode: StatusCodes.Status404NotFound,
                title: "Not awaiting review");
    }

    // YouTube video IDs are 11 characters today; the limit only keeps out what cannot be an ID.
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex VideoId();
}
