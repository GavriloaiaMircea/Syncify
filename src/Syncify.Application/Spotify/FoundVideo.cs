using Syncify.Application.YouTube;
using Syncify.Domain.Matching;

namespace Syncify.Application.Spotify;

/// <summary>One searched video: what its title says and the best Spotify track for it.</summary>
public sealed record FoundVideo(YouTubeVideo Video, ParsedTitle Parsed, TrackSearchResult Search);
