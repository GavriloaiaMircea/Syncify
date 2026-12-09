namespace Syncify.Application.Spotify.Playlists;

/// <summary>
/// The connected user's Spotify playlists. Every call is made with the user's access token, which the client gets
/// (and refreshes) itself; when the stored login no longer works the result says so instead of throwing.
/// </summary>
public interface ISpotifyPlaylistClient
{
    /// <summary>Creates a private playlist in the connected account.</summary>
    Task<SpotifyPlaylistResult<SpotifyCreatedPlaylist>> CreatePlaylistAsync(
        string name,
        string? description,
        CancellationToken cancellationToken);

    /// <summary>
    /// Appends the tracks at the end of the playlist, in order, in requests of at most 100. Returns the playlist's
    /// snapshot ID after the last request. When a later request fails, the earlier ones have already been added: read
    /// the playlist back before trying again.
    /// </summary>
    /// <param name="trackUris">Spotify URIs such as <c>spotify:track:4uLU6hMCjMI75M1A2tKUQC</c>; at least one.</param>
    Task<SpotifyPlaylistResult<string>> AddTracksAsync(
        string playlistId,
        IReadOnlyList<string> trackUris,
        CancellationToken cancellationToken);

    /// <summary>
    /// The URIs of the playlist's tracks in playlist order, reading every page. Local files, podcast episodes and
    /// items Spotify no longer has are left out.
    /// </summary>
    Task<SpotifyPlaylistResult<IReadOnlyList<string>>> GetTrackUrisAsync(
        string playlistId,
        CancellationToken cancellationToken);
}
