namespace Syncify.Domain.Sync;

/// <param name="ToAdd">The tracks to append, in source playlist order.</param>
/// <param name="AlreadyInPlaylist">
/// Videos whose track is already in the Spotify playlist: nothing to add, but they count as synced from now on.
/// </param>
public sealed record SyncPlan(IReadOnlyList<PlannedAddition> ToAdd, IReadOnlyList<string> AlreadyInPlaylist);
