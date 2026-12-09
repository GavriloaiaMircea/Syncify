using System.Text.Json.Serialization;

namespace Syncify.Infrastructure.Spotify;

// Only the fields the client reads.

internal sealed record TokenResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn);

internal sealed record TokenErrorResponse([property: JsonPropertyName("error")] string? Error);

internal sealed record SearchResponse(TrackPage Tracks);

internal sealed record TrackPage(IReadOnlyList<TrackObject> Items);

internal sealed record TrackObject(
    string Id,
    string Name,
    [property: JsonPropertyName("duration_ms")] int DurationMs,
    [property: JsonPropertyName("is_playable")] bool? IsPlayable,
    IReadOnlyList<ArtistObject> Artists,
    AlbumObject Album);

internal sealed record ArtistObject(string Name);

internal sealed record AlbumObject(string Name);

internal sealed record ApiErrorResponse(ApiError? Error);

/// <summary>
/// Spotify's error body. On a 429, <see cref="Reason"/> is "QUOTA_EXCEEDED" when the developer account's quota is
/// used up; a 429 without a reason is a short rate limit.
/// </summary>
internal sealed record ApiError(string? Message, string? Reason)
{
    public const string QuotaExceededReason = "QUOTA_EXCEEDED";

    public bool IsQuotaExceeded => Reason == QuotaExceededReason;
}

internal sealed record UserTokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("scope")] string? Scope);

internal sealed record UserProfileResponse(
    [property: JsonPropertyName("account_id")] string? AccountId,
    [property: JsonPropertyName("display_name")] string? DisplayName);
