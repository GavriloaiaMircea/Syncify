namespace Syncify.Domain.Sync;

/// <summary>One entry of the source playlist, in playlist order. The same video can appear more than once.</summary>
public sealed record PlaylistEntry(string VideoId, bool IsAvailable);
