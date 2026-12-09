namespace Syncify.Domain.Sync;

/// <summary>
/// Where a link stands after a run. Every count but <see cref="Added"/> is over the distinct videos of the source
/// playlist, so a video that appears twice counts once.
/// </summary>
/// <param name="Added">Tracks appended to the Spotify playlist in this run.</param>
/// <param name="StillToSearch">Available videos with no stored match yet, e.g. because the run was rate limited.</param>
public sealed record SyncCounts(int Added, int Matched, int NeedsReview, int NotFound, int Unavailable, int StillToSearch)
{
    public static SyncCounts Of(
        IReadOnlyList<PlaylistEntry> entries,
        IReadOnlyDictionary<string, VideoMatch> matches,
        int added)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(matches);

        var available = entries.Where(entry => entry.IsAvailable).Select(entry => entry.VideoId).ToHashSet(StringComparer.Ordinal);
        var unavailable = entries
            .Where(entry => !entry.IsAvailable && !available.Contains(entry.VideoId))
            .Select(entry => entry.VideoId)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var statuses = available.Select(videoId => matches.GetValueOrDefault(videoId)?.Status).ToList();

        return new SyncCounts(
            added,
            statuses.Count(status => status == VideoMatchStatus.Matched),
            statuses.Count(status => status == VideoMatchStatus.NeedsReview),
            statuses.Count(status => status == VideoMatchStatus.NotFound),
            unavailable,
            statuses.Count(status => status is null));
    }
}
