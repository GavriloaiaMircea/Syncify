using System.Net;

namespace Syncify.Infrastructure.Spotify;

/// <summary>
/// Sends a Spotify API request and sends it again after a short rate limit, a few times at most. Gives up at once on
/// a quota error, which Spotify asks never to retry automatically, and on a wait longer than
/// <see cref="SpotifyOptions.MaxRateLimitWait"/>.
/// </summary>
internal static class SpotifyRateLimitRetries
{
    private const int MaxRetries = 3;

    /// <returns>
    /// The response, which the caller disposes, unless the request stayed rate limited: then null and how long
    /// Spotify asked to wait.
    /// </returns>
    public static async Task<(HttpResponseMessage? Response, TimeSpan RetryAfter)> SendAsync(
        HttpClient http,
        Func<HttpRequestMessage> createRequest,
        SpotifyOptions settings,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = createRequest();
            var response = await http.SendAsync(request, cancellationToken);
            if (response.StatusCode != HttpStatusCode.TooManyRequests)
            {
                return (response, TimeSpan.Zero);
            }

            using (response)
            {
                var retryAfter = SpotifyRetryAfter.Read(response, timeProvider.GetUtcNow());
                var error = await SpotifyErrorBody.ReadAsync(response, cancellationToken);
                if (error is { IsQuotaExceeded: true } || attempt == MaxRetries || retryAfter > settings.MaxRateLimitWait)
                {
                    return (null, retryAfter);
                }
            }

            // SpotifyRateLimitHandler holds the retry, and every other request, until Retry-After has passed.
        }
    }
}
