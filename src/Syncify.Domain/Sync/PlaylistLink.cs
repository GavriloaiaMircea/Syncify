using Syncify.Domain.Playlists;

namespace Syncify.Domain.Sync;

/// <summary>
/// A YouTube playlist kept in sync with a Spotify playlist Syncify created for it. Remembers which videos it has
/// synced, so a track the owner removed from the Spotify playlist by hand is not added back.
/// </summary>
public sealed class PlaylistLink
{
    private readonly HashSet<string> syncedVideoIds;

    private PlaylistLink(
        Guid id,
        YouTubePlaylistId youTubePlaylistId,
        string spotifyPlaylistId,
        DateTimeOffset createdAt,
        HashSet<string> syncedVideoIds,
        SyncRunSummary? lastRun,
        DateTimeOffset? retryNotBefore)
    {
        Id = id;
        YouTubePlaylistId = youTubePlaylistId;
        SpotifyPlaylistId = spotifyPlaylistId;
        CreatedAt = createdAt;
        this.syncedVideoIds = syncedVideoIds;
        LastRun = lastRun;
        RetryNotBefore = retryNotBefore;
    }

    public Guid Id { get; }

    public YouTubePlaylistId YouTubePlaylistId { get; }

    public string SpotifyPlaylistId { get; }

    public Uri SpotifyPlaylistUrl => new($"https://open.spotify.com/playlist/{SpotifyPlaylistId}");

    public DateTimeOffset CreatedAt { get; }

    /// <summary>Videos whose track this link added to the Spotify playlist, or found already there.</summary>
    public IReadOnlySet<string> SyncedVideoIds => syncedVideoIds;

    public SyncRunSummary? LastRun { get; private set; }

    /// <summary>Set when Spotify rate limited the last run: until then "Sync now" is refused.</summary>
    public DateTimeOffset? RetryNotBefore { get; }

    public bool MayRunAt(DateTimeOffset now) => RetryNotBefore is not { } notBefore || now >= notBefore;

    public static PlaylistLink Create(YouTubePlaylistId youTubePlaylistId, string spotifyPlaylistId, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        var now = timeProvider.GetUtcNow();
        return Restore(Guid.CreateVersion7(now), youTubePlaylistId, spotifyPlaylistId, now, [], null);
    }

    /// <summary>A link read back from storage.</summary>
    public static PlaylistLink Restore(
        Guid id,
        YouTubePlaylistId youTubePlaylistId,
        string spotifyPlaylistId,
        DateTimeOffset createdAt,
        IEnumerable<string> syncedVideoIds,
        SyncRunSummary? lastRun,
        DateTimeOffset? retryNotBefore = null)
    {
        ArgumentNullException.ThrowIfNull(youTubePlaylistId);
        ArgumentException.ThrowIfNullOrWhiteSpace(spotifyPlaylistId);
        ArgumentNullException.ThrowIfNull(syncedVideoIds);

        return new PlaylistLink(
            id,
            youTubePlaylistId,
            spotifyPlaylistId,
            createdAt.ToUniversalTime(),
            syncedVideoIds.ToHashSet(StringComparer.Ordinal),
            lastRun,
            retryNotBefore?.ToUniversalTime());
    }

    /// <summary>
    /// What to add to the Spotify playlist: every matched track, in source order, whose video this link has never
    /// synced and that is not in the Spotify playlist yet. Each track is added once, however many videos match it.
    /// Unavailable entries are skipped even if they were matched while they were still up.
    /// </summary>
    /// <param name="spotifyTrackIds">The IDs of the tracks in the Spotify playlist now.</param>
    public SyncPlan PlanAdditions(
        IReadOnlyList<PlaylistEntry> entries,
        IReadOnlyDictionary<string, VideoMatch> matches,
        IEnumerable<string> spotifyTrackIds)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(spotifyTrackIds);

        var inPlaylist = spotifyTrackIds.ToHashSet(StringComparer.Ordinal);
        var planned = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var toAdd = new List<string>();
        var alreadyInPlaylist = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            if (!entry.IsAvailable
                || syncedVideoIds.Contains(entry.VideoId)
                || !matches.TryGetValue(entry.VideoId, out var match)
                || match.Status != VideoMatchStatus.Matched
                || !seen.Add(entry.VideoId))
            {
                continue;
            }

            var trackId = match.SpotifyTrackId!;
            if (inPlaylist.Contains(trackId))
            {
                alreadyInPlaylist.Add(entry.VideoId);
            }
            else if (planned.TryGetValue(trackId, out var videoIds))
            {
                videoIds.Add(entry.VideoId);
            }
            else
            {
                planned[trackId] = [entry.VideoId];
                toAdd.Add(trackId);
            }
        }

        return new SyncPlan(
            toAdd.Select(trackId => new PlannedAddition(trackId, planned[trackId])).ToList(),
            alreadyInPlaylist);
    }

    public void MarkSynced(IEnumerable<string> videoIds)
    {
        ArgumentNullException.ThrowIfNull(videoIds);
        syncedVideoIds.UnionWith(videoIds);
    }

    public void RecordRun(SyncRunSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        LastRun = summary;
    }
}
