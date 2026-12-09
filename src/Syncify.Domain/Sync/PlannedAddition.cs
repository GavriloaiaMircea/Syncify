namespace Syncify.Domain.Sync;

/// <summary>A track to append to the Spotify playlist, and the videos it stands for (more than one when several match it).</summary>
public sealed record PlannedAddition(string SpotifyTrackId, IReadOnlyList<string> VideoIds);
