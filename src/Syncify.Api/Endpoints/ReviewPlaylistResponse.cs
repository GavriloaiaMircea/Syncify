namespace Syncify.Api.Endpoints;

/// <param name="Id">The link's ID, as in /playlists.</param>
/// <param name="Position">The video's position in the YouTube playlist, counted from 0.</param>
internal sealed record ReviewPlaylistResponse(Guid Id, string YouTubePlaylistId, Uri YouTubePlaylistUrl, int Position);
