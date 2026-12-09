namespace Syncify.Application.Spotify.Login;

public static class SpotifyScopes
{
    /// <summary>
    /// The scopes the login asks for. The read scopes are not used yet; they are asked for now so the owner does not
    /// have to log in again when Spotify → YouTube sync arrives.
    /// </summary>
    public static IReadOnlyList<string> Requested { get; } =
    [
        "playlist-read-private",
        "playlist-read-collaborative",
        "playlist-modify-private",
        "playlist-modify-public",
    ];
}
