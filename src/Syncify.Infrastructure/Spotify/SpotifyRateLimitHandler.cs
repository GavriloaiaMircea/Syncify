using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;

namespace Syncify.Infrastructure.Spotify;

/// <summary>Sends Spotify API requests through the shared <see cref="SpotifyRequestGate"/>.</summary>
internal sealed partial class SpotifyRateLimitHandler(
    SpotifyRequestGate gate,
    TimeProvider timeProvider,
    ILogger<SpotifyRateLimitHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (await gate.WaitForTurnAsync(cancellationToken) is { } remainingPause)
        {
            // Answer for Spotify: a request sent during a long pause would only be rejected and prolong it.
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                RequestMessage = request,
                Headers = { RetryAfter = new RetryConditionHeaderValue(remainingPause) },
            };
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var retryAfter = SpotifyRetryAfter.Read(response, timeProvider.GetUtcNow());
            gate.Pause(retryAfter);

            var error = await SpotifyErrorBody.ReadAsync(response, cancellationToken);
            LogPauseStarted(logger, error is { IsQuotaExceeded: true } ? "quota exceeded" : "rate limit", retryAfter);
        }

        return response;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Spotify answered 429 ({Kind}); pausing all Spotify requests for {RetryAfter}")]
    private static partial void LogPauseStarted(ILogger logger, string kind, TimeSpan retryAfter);
}
