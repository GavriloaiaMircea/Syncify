namespace Syncify.Application.Spotify.Login;

/// <summary>The tokens a successful code exchange returns.</summary>
public sealed record SpotifyUserTokens(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    IReadOnlyList<string> GrantedScopes)
{
    // Keeps tokens out of logs and exception messages that format the record.
    public override string ToString() =>
        $"{nameof(SpotifyUserTokens)} {{ AccessTokenExpiresAt = {AccessTokenExpiresAt:O}, GrantedScopes = {string.Join(' ', GrantedScopes)} }}";
}
