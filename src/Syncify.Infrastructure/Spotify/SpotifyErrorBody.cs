using System.Text.Json;

namespace Syncify.Infrastructure.Spotify;

internal static class SpotifyErrorBody
{
    /// <summary>
    /// Reads the error from a failed response, or null when the body is not Spotify's JSON error. Reads the buffered
    /// string rather than the stream, so <see cref="SpotifyRateLimitHandler"/> and the client can both read it.
    /// </summary>
    public static async Task<ApiError?> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ApiErrorResponse>(text, JsonSerializerOptions.Web)?.Error;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
