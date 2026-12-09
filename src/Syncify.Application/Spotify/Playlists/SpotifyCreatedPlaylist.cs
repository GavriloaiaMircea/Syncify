namespace Syncify.Application.Spotify.Playlists;

/// <param name="Url">The playlist's page on open.spotify.com, for linking back to Spotify.</param>
public sealed record SpotifyCreatedPlaylist(string Id, Uri Url);
