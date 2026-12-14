using Microsoft.EntityFrameworkCore;
using Syncify.Application.Review;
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
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO playlist_link_videos (link_id, youtube_video_id, synced_at)
            SELECT {linkId}, video_id, {syncedAt.ToUniversalTime()} FROM unnest({ids}) AS video_id
            ON CONFLICT DO NOTHING
            """,
            cancellationToken);
        await db.LinkReviewVideos
            .Where(video => video.LinkId == linkId && ids.Contains(video.YouTubeVideoId))
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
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
        var snapshots = await db.ReviewSnapshots.AsNoTracking()
            .Where(snapshot => ids.Contains(snapshot.YouTubeVideoId))
            .ToDictionaryAsync(snapshot => snapshot.YouTubeVideoId, StringComparer.Ordinal, cancellationToken);

        return rows.ToDictionary(
            row => row.YouTubeVideoId,
            row => VideoMatch.Restore(
                row.YouTubeVideoId,
                row.Status,
                row.SpotifyTrackId,
                row.MatchedAt,
                row.ResolvedByOwner,
                snapshots.TryGetValue(row.YouTubeVideoId, out var snapshot) ? ToSnapshot(snapshot) : null),
            StringComparer.Ordinal);
    }

    public async Task AddMatchAsync(VideoMatch match, LinkPosition foundIn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(foundIn);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // A NeedsReview match without a snapshot was stored before snapshots were kept; this search replaces it.
        var stored = await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO video_matches (youtube_video_id, status, spotify_track_id, matched_at, resolved_by_owner)
            VALUES ({match.VideoId}, {match.Status.ToString()}, {match.SpotifyTrackId}, {match.MatchedAt.ToUniversalTime()}, {match.ResolvedByOwner})
            ON CONFLICT (youtube_video_id) DO UPDATE SET
                status = excluded.status,
                spotify_track_id = excluded.spotify_track_id,
                matched_at = excluded.matched_at,
                resolved_by_owner = excluded.resolved_by_owner
            WHERE video_matches.status = {nameof(VideoMatchStatus.NeedsReview)}
                AND NOT EXISTS (SELECT 1 FROM review_snapshots s WHERE s.youtube_video_id = video_matches.youtube_video_id)
            """,
            cancellationToken);

        if (stored == 1 && match.Review is { } review)
        {
            db.ReviewSnapshots.Add(ToRow(match.VideoId, review));
            db.LinkReviewVideos.Add(new LinkReviewVideoRow
            {
                LinkId = foundIn.LinkId,
                YouTubeVideoId = match.VideoId,
                Position = foundIn.Position,
            });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task SaveReviewVideosAsync(Guid linkId, IReadOnlyDictionary<string, int> positions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(positions);

        string[] ids = [.. positions.Keys];
        int[] at = [.. ids.Select(id => positions[id])];
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.LinkReviewVideos.Where(video => video.LinkId == linkId).ExecuteDeleteAsync(cancellationToken);

        // Checked against what is stored now, not what the run read: the owner may have rejected a video meanwhile.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO link_review_videos (link_id, youtube_video_id, position)
            SELECT {linkId}, v.video_id, v.position
            FROM unnest({ids}, {at}) AS v(video_id, position)
            JOIN video_matches m ON m.youtube_video_id = v.video_id
            WHERE (m.status = {nameof(VideoMatchStatus.NeedsReview)}
                    AND EXISTS (SELECT 1 FROM review_snapshots s WHERE s.youtube_video_id = m.youtube_video_id))
                OR (m.status = {nameof(VideoMatchStatus.Matched)} AND m.resolved_by_owner
                    AND NOT EXISTS (SELECT 1 FROM playlist_link_videos p WHERE p.link_id = {linkId} AND p.youtube_video_id = m.youtube_video_id))
            """,
            cancellationToken);
        await DeleteUnneededSnapshotsAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PendingReview>> ListReviewsAsync(CancellationToken cancellationToken)
    {
        var pending = await (
                from snapshot in db.ReviewSnapshots.AsNoTracking()
                join match in db.VideoMatches.AsNoTracking() on snapshot.YouTubeVideoId equals match.YouTubeVideoId
                where match.Status == VideoMatchStatus.NeedsReview
                select new { Snapshot = snapshot, match.MatchedAt })
            .ToListAsync(cancellationToken);
        var placements = await (
                from video in db.LinkReviewVideos.AsNoTracking()
                join link in db.PlaylistLinks.AsNoTracking() on video.LinkId equals link.Id
                join snapshot in db.ReviewSnapshots.AsNoTracking() on video.YouTubeVideoId equals snapshot.YouTubeVideoId
                orderby link.CreatedAt, link.Id
                select new { video.YouTubeVideoId, video.LinkId, link.YouTubePlaylistId, video.Position })
            .ToListAsync(cancellationToken);

        var linkOrder = placements.Select(placement => placement.LinkId).Distinct().Select((id, index) => (id, index)).ToDictionary();
        var byVideo = placements
            .GroupBy(placement => placement.YouTubeVideoId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<ReviewPlacement>)[.. group.Select(placement =>
                    new ReviewPlacement(placement.LinkId, ParsePlaylistId(placement.LinkId, placement.YouTubePlaylistId), placement.Position))],
                StringComparer.Ordinal);

        return
        [
            .. pending
                .Select(row => new PendingReview(
                    row.Snapshot.YouTubeVideoId,
                    ToSnapshot(row.Snapshot),
                    row.MatchedAt,
                    byVideo.GetValueOrDefault(row.Snapshot.YouTubeVideoId) ?? []))
                .OrderBy(review => review.Playlists.Count == 0 ? int.MaxValue : linkOrder[review.Playlists[0].LinkId])
                .ThenBy(review => review.Playlists.Count == 0 ? int.MaxValue : review.Playlists[0].Position)
                .ThenBy(review => review.FoundAt)
                .ThenBy(review => review.VideoId, StringComparer.Ordinal),
        ];
    }

    public async Task<bool> ResolveReviewAsync(VideoMatch resolved, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        if (!resolved.ResolvedByOwner)
        {
            throw new ArgumentException("Not a match the owner resolved.", nameof(resolved));
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var videoId = resolved.VideoId;

        // The row lock taken here makes a second answer that raced this one wait, then find it resolved.
        var updated = await db.VideoMatches
            .Where(match => match.YouTubeVideoId == videoId
                && match.Status == VideoMatchStatus.NeedsReview
                && db.ReviewSnapshots.Any(snapshot => snapshot.YouTubeVideoId == videoId))
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(match => match.Status, resolved.Status)
                    .SetProperty(match => match.SpotifyTrackId, resolved.SpotifyTrackId)
                    .SetProperty(match => match.MatchedAt, resolved.MatchedAt.ToUniversalTime())
                    .SetProperty(match => match.ResolvedByOwner, true),
                cancellationToken);
        if (updated == 0)
        {
            return false;
        }

        await db.ReviewSnapshots.Where(snapshot => snapshot.YouTubeVideoId == videoId).ExecuteDeleteAsync(cancellationToken);
        if (resolved.Status != VideoMatchStatus.Matched)
        {
            // An accepted video stays a review video of its links until each has added it, so an unlink in between
            // keeps the track ID; a rejected one is needed by no link.
            await db.LinkReviewVideos.Where(video => video.YouTubeVideoId == videoId).ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteLinkAsync(Guid linkId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.PlaylistLinkVideos.Where(video => video.LinkId == linkId).ExecuteDeleteAsync(cancellationToken);
        await db.LinkReviewVideos.Where(video => video.LinkId == linkId).ExecuteDeleteAsync(cancellationToken);
        if (await db.PlaylistLinks.Where(link => link.Id == linkId).ExecuteDeleteAsync(cancellationToken) == 0)
        {
            return false;
        }

        // Every orphaned track ID goes, not only this link's: a match another link found but has not added yet is
        // searched again by that link's next run. One the owner accepted is kept while a link still has it to add.
        await db.VideoMatches
            .Where(match => match.SpotifyTrackId != null
                && !db.PlaylistLinkVideos.Any(video => video.YouTubeVideoId == match.YouTubeVideoId)
                && !db.LinkReviewVideos.Any(video => video.YouTubeVideoId == match.YouTubeVideoId))
            .ExecuteDeleteAsync(cancellationToken);
        await DeleteUnneededSnapshotsAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task DeleteAllAsync(CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.LinkReviewVideos.ExecuteDeleteAsync(cancellationToken);
        await db.ReviewSnapshots.ExecuteDeleteAsync(cancellationToken);
        await db.PlaylistLinkVideos.ExecuteDeleteAsync(cancellationToken);
        await db.PlaylistLinks.ExecuteDeleteAsync(cancellationToken);
        await db.VideoMatches.ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // The match stays NeedsReview without a snapshot, so a link that contains the video later searches it again.
    private Task<int> DeleteUnneededSnapshotsAsync(CancellationToken cancellationToken) =>
        db.ReviewSnapshots
            .Where(snapshot => !db.LinkReviewVideos.Any(video => video.YouTubeVideoId == snapshot.YouTubeVideoId))
            .ExecuteDeleteAsync(cancellationToken);

    private static ReviewSnapshot ToSnapshot(ReviewSnapshotRow row) =>
        new(
            row.VideoTitle,
            row.ChannelTitle,
            new ReviewCandidate(row.SpotifyTrackId, row.TrackName, row.ArtistNames, TimeSpan.FromMilliseconds(row.DurationMs)));

    private static ReviewSnapshotRow ToRow(string videoId, ReviewSnapshot snapshot) =>
        new()
        {
            YouTubeVideoId = videoId,
            VideoTitle = snapshot.VideoTitle,
            ChannelTitle = snapshot.ChannelTitle,
            SpotifyTrackId = snapshot.Candidate.SpotifyTrackId,
            TrackName = snapshot.Candidate.TrackName,
            ArtistNames = [.. snapshot.Candidate.Artists],
            DurationMs = checked((int)snapshot.Candidate.Duration.TotalMilliseconds),
        };

    private static YouTubePlaylistId ParsePlaylistId(Guid linkId, string value) =>
        YouTubePlaylistId.TryParse(value, out var id)
            ? id
            : throw new InvalidOperationException($"Link {linkId} has an invalid YouTube playlist ID.");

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
