namespace Syncify.Application.Spotify.Login;

/// <param name="ReconnectSoon">
/// True when the refresh token expires within <see cref="SpotifyConnectionService.ReconnectWarning"/>: the owner
/// should log in again before syncing stops working.
/// </param>
public sealed record SpotifyConnectionStatus(
    bool Connected,
    string? DisplayName,
    DateTimeOffset? AuthorizedAt,
    DateTimeOffset? RefreshTokenExpiresAt,
    bool ReconnectSoon)
{
    public static SpotifyConnectionStatus NotConnected { get; } = new(false, null, null, null, false);
}
