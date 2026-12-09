namespace Syncify.Application.Spotify.Playlists;

/// <summary>Converts between Spotify track IDs, which Syncify stores, and the track URIs the playlist API uses.</summary>
public static class SpotifyTrackUri
{
    private const string Prefix = "spotify:track:";

    /// <summary>The most track URIs Spotify accepts in one add request.</summary>
    public const int MaxPerAddRequest = 100;

    public static string FromId(string trackId) => Prefix + trackId;

    /// <summary>The track ID of a track URI; null for anything else, such as an episode.</summary>
    public static string? ToId(string uri) =>
        uri.StartsWith(Prefix, StringComparison.Ordinal) && uri.Length > Prefix.Length ? uri[Prefix.Length..] : null;
}
