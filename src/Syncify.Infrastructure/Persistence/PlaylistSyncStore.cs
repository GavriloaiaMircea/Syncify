using Microsoft.EntityFrameworkCore;
using Syncify.Application.Sync;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Infrastructure.Persistence;

internal sealed class PlaylistSyncStore(SyncifyDbContext db) : IPlaylistSyncStore
{
    public async Task<PlaylistLink?> GetLinkAsync(Guid linkId, CancellationToken cancellationToken) =>
        ToLink(await Links().SingleOrDefaultAsync(link => link.Id == linkId, cancellationToken));

    public async Task<PlaylistLink?> FindLinkAsync(YouTubePlaylistId youTubePlaylistId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(youTubePlaylistId);
        return ToLink(await Links().SingleOrDefaultAsync(link => link.YouTubePlaylistId == youTubePlaylistId.Value, cancellationToken));
    }

    public async Task<IReadOnlyList<PlaylistLink>> ListLinksAsync(CancellationToken cancellationToken)
    {
        var rows = await Links().OrderBy(link => link.CreatedAt).ThenBy(link => link.Id).ToListAsync(cancellationToken);
        return [.. rows.Select(row => ToLink(row)!)];
    }

    public async Task AddLinkAsync(PlaylistLink link, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);

        var row = new PlaylistLinkRow
        {
            Id = link.Id,
            YouTubePlaylistId = link.YouTubePlaylistId.Value,
            SpotifyPlaylistId = link.SpotifyPlaylistId,
            CreatedAt = link.CreatedAt,
            RetryNotBefore = link.RetryNotBefore,
        };
        WriteLastRun(row, link.LastRun);
        row.SyncedVideos.AddRange(link.SyncedVideoIds.Select(videoId => new PlaylistLinkVideoRow
        {
            LinkId = link.Id,
            YouTubeVideoId = videoId,
            SyncedAt = link.CreatedAt,
        }));

        db.PlaylistLinks.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            // Every other write goes straight to the database; nothing should stay tracked.
            db.ChangeTracker.Clear();
        }
    }

    public async Task AddSyncedVideosAsync(
        Guid linkId,
        IReadOnlyCollection<string> videoIds,
        DateTimeOffset syncedAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(videoIds);
        if (videoIds.Count == 0)
        {
            return;
        }

        string[] ids = [.. videoIds];
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO playlist_link_videos (link_id, youtube_video_id, synced_at)
            SELECT {linkId}, video_id, {syncedAt.ToUniversalTime()} FROM unnest({ids}) AS video_id
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);
    }

    public async Task SaveLastRunAsync(Guid linkId, SyncRunSummary summary, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var counts = summary.Counts;
        await db.PlaylistLinks
            .Where(link => link.Id == linkId)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(link => link.LastRunStartedAt, summary.StartedAt.ToUniversalTime())
                    .SetProperty(link => link.LastRunFinishedAt, summary.FinishedAt.ToUniversalTime())
                    .SetProperty(link => link.LastRunOutcome, summary.Outcome)
                    .SetProperty(link => link.LastRunAdded, counts == null ? null : counts.Added)
                    .SetProperty(link => link.LastRunMatched, counts == null ? null : counts.Matched)
                    .SetProperty(link => link.LastRunNeedsReview, counts == null ? null : counts.NeedsReview)
                    .SetProperty(link => link.LastRunNotFound, counts == null ? null : counts.NotFound)
                    .SetProperty(link => link.LastRunUnavailable, counts == null ? null : counts.Unavailable)
                    .SetProperty(link => link.LastRunStillToSearch, counts == null ? null : counts.StillToSearch),
                cancellationToken);
    }

    public async Task SaveRetryNotBeforeAsync(Guid linkId, DateTimeOffset? retryNotBefore, CancellationToken cancellationToken)
    {
        var value = retryNotBefore?.ToUniversalTime();
        await db.PlaylistLinks
            .Where(link => link.Id == linkId)
            .ExecuteUpdateAsync(set => set.SetProperty(link => link.RetryNotBefore, value), cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, VideoMatch>> GetMatchesAsync(
        IReadOnlyCollection<string> videoIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(videoIds);

        string[] ids = [.. videoIds];
        var rows = await db.VideoMatches.AsNoTracking()
            .Where(match => ids.Contains(match.YouTubeVideoId))
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(
            row => row.YouTubeVideoId,
            row => VideoMatch.Restore(row.YouTubeVideoId, row.Status, row.SpotifyTrackId, row.MatchedAt),
            StringComparer.Ordinal);
    }

    public async Task AddMatchAsync(VideoMatch match, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(match);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO video_matches (youtube_video_id, status, spotify_track_id, matched_at)
            VALUES ({match.VideoId}, {match.Status.ToString()}, {match.SpotifyTrackId}, {match.MatchedAt.ToUniversalTime()})
            ON CONFLICT (youtube_video_id) DO NOTHING
            """,
            cancellationToken);
    }

    public async Task<bool> DeleteLinkAsync(Guid linkId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.PlaylistLinkVideos.Where(video => video.LinkId == linkId).ExecuteDeleteAsync(cancellationToken);
        if (await db.PlaylistLinks.Where(link => link.Id == linkId).ExecuteDeleteAsync(cancellationToken) == 0)
        {
            return false;
        }

        // Every orphaned track ID goes, not only this link's: a match another link found but has not added yet is
        // searched again by that link's next run.
        await db.VideoMatches
            .Where(match => match.SpotifyTrackId != null
                && !db.PlaylistLinkVideos.Any(video => video.YouTubeVideoId == match.YouTubeVideoId))
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task DeleteAllAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.PlaylistLinkVideos.ExecuteDeleteAsync(cancellationToken);
        await db.PlaylistLinks.ExecuteDeleteAsync(cancellationToken);
        await db.VideoMatches.ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private IQueryable<PlaylistLinkRow> Links() =>
        db.PlaylistLinks.AsNoTracking().Include(link => link.SyncedVideos).AsSplitQuery();

    private static PlaylistLink? ToLink(PlaylistLinkRow? row)
    {
        if (row is null)
        {
            return null;
        }

        if (!YouTubePlaylistId.TryParse(row.YouTubePlaylistId, out var youTubePlaylistId))
        {
            throw new InvalidOperationException($"Link {row.Id} has an invalid YouTube playlist ID.");
        }

        return PlaylistLink.Restore(
            row.Id,
            youTubePlaylistId,
            row.SpotifyPlaylistId,
            row.CreatedAt,
            row.SyncedVideos.Select(video => video.YouTubeVideoId),
            ReadLastRun(row),
            row.RetryNotBefore);
    }

    private static SyncRunSummary? ReadLastRun(PlaylistLinkRow row)
    {
        if (row.LastRunOutcome is not { } outcome)
        {
            return null;
        }

        var counts = row.LastRunAdded is { } added
            ? new SyncCounts(
                added,
                row.LastRunMatched!.Value,
                row.LastRunNeedsReview!.Value,
                row.LastRunNotFound!.Value,
                row.LastRunUnavailable!.Value,
                row.LastRunStillToSearch!.Value)
            : null;

        return new SyncRunSummary(row.LastRunStartedAt!.Value, row.LastRunFinishedAt!.Value, outcome, counts);
    }

    private static void WriteLastRun(PlaylistLinkRow row, SyncRunSummary? summary)
    {
        row.LastRunStartedAt = summary?.StartedAt.ToUniversalTime();
        row.LastRunFinishedAt = summary?.FinishedAt.ToUniversalTime();
        row.LastRunOutcome = summary?.Outcome;
        row.LastRunAdded = summary?.Counts?.Added;
        row.LastRunMatched = summary?.Counts?.Matched;
        row.LastRunNeedsReview = summary?.Counts?.NeedsReview;
        row.LastRunNotFound = summary?.Counts?.NotFound;
        row.LastRunUnavailable = summary?.Counts?.Unavailable;
        row.LastRunStillToSearch = summary?.Counts?.StillToSearch;
    }
}
