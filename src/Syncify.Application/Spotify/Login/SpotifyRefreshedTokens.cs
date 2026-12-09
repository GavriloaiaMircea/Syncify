namespace Syncify.Application.Spotify.Login;

/// <summary>What a token refresh returns.</summary>
/// <param name="RefreshToken">
/// A new refresh token when Spotify rotated it, otherwise null. The old one stops working once a new one is issued.
/// </param>
public sealed record SpotifyRefreshedTokens(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string? RefreshToken)
{
    // Keeps tokens out of logs and exception messages that format the record.
    public override string ToString() =>
        $"{nameof(SpotifyRefreshedTokens)} {{ AccessTokenExpiresAt = {AccessTokenExpiresAt:O}, Rotated = {RefreshToken is not null} }}";
}
