namespace Syncify.Api.Endpoints;

/// <summary>The Spotify track the matcher was not sure about.</summary>
internal sealed record ReviewCandidateResponse(Uri SpotifyTrackUrl, string Name, IReadOnlyList<string> Artists, long DurationMs);
