namespace Syncify.Api.Endpoints;

/// <param name="YouTubeLink">A YouTube playlist link or ID. The playlist must be public or unlisted.</param>
internal sealed record LinkPlaylistRequest(string? YouTubeLink);
