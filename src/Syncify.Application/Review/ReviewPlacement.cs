using Syncify.Domain.Playlists;

namespace Syncify.Application.Review;

/// <summary>A linked playlist that contains a video awaiting review, and the video's position in it.</summary>
public sealed record ReviewPlacement(Guid LinkId, YouTubePlaylistId YouTubePlaylistId, int Position);
