using Syncify.Application.Spotify;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Spotify.Playlists;
using Syncify.Application.YouTube;
using Syncify.Domain.Matching;
using Syncify.Domain.Sync;

namespace Syncify.Application.Sync;

/// <summary>
/// Syncs a link from YouTube to Spotify, add-only: searches the videos that have no stored match yet, then appends
/// the matched tracks the link has never synced. Every match and every added batch is stored as soon as it is done,
/// so a run that is rate limited or interrupted resumes where it stopped.
/// </summary>
public sealed class PlaylistSyncService(
    IYouTubeClient youTube,
    VideoTrackSearch search,
    ISpotifyPlaylistClient spotifyPlaylists,
    SpotifyUserTokenService spotifyTokens,
    IPlaylistSyncStore store,
    SyncLeases leases,
    TimeProvider timeProvider)
{
    public async Task<PlaylistSyncResult> SyncAsync(Guid linkId, CancellationToken cancellationToken)
    {
        var attempt = leases.TryAcquire(SyncLeases.SyncKey(linkId), cancellationToken);
        if (!attempt.IsAcquired)
        {
            return attempt.Refusal == SyncLeaseRefusal.Blocked ? PlaylistSyncResult.Disconnected : PlaylistSyncResult.AlreadyRunning;
        }

        using var lease = attempt.Lease;
        try
        {
            return await RunAsync(linkId, lease.Token);
        }
        catch (OperationCanceledException) when (lease.WasStopped && !cancellationToken.IsCancellationRequested)
        {
            // A disconnect or an unlink deleted the link while it ran; there is nothing left to record the run on.
            return PlaylistSyncResult.Disconnected;
        }
    }

    private async Task<PlaylistSyncResult> RunAsync(Guid linkId, CancellationToken cancellationToken)
    {
        var link = await store.GetLinkAsync(linkId, cancellationToken);
        if (link is null)
        {
            return PlaylistSyncResult.LinkNotFound;
        }

        var run = new Run(link, timeProvider.GetUtcNow());

        // Checked first so a run without a working login does not spend search quota it cannot use.
        var token = await spotifyTokens.GetAccessTokenAsync(cancellationToken);
        switch (token.Status)
        {
            case SpotifyAccessTokenStatus.NotConnected:
                return await FinishAsync(run, SyncRunOutcome.NotConnected, cancellationToken);
            case SpotifyAccessTokenStatus.ReconnectRequired:
                return await FinishAsync(run, SyncRunOutcome.ReconnectRequired, cancellationToken);
            case SpotifyAccessTokenStatus.RateLimited:
                return await FinishAsync(run, SyncRunOutcome.RateLimited, cancellationToken, retryAfter: token.RetryAfter);
        }

        var playlist = await youTube.GetPlaylistAsync(link.YouTubePlaylistId, cancellationToken);
        if (!playlist.IsSuccess)
        {
            return await FinishAsync(run, SyncRunOutcome.YouTubeFailed, cancellationToken, youTubeError: playlist.Error);
        }

        var videos = playlist.Playlist.Videos;
        run.Entries = videos.Select(video => new PlaylistEntry(video.VideoId, video.Availability == VideoAvailability.Available)).ToList();
        var videoIds = run.Entries.Select(entry => entry.VideoId).Distinct(StringComparer.Ordinal).ToList();
        var stored = await store.GetMatchesAsync(videoIds, cancellationToken);
        run.Matches = new Dictionary<string, VideoMatch>(stored, StringComparer.Ordinal);

        var retryAfter = await SearchUnmatchedAsync(link.Id, videos, run.Matches, cancellationToken);

        // Also after a rate limit: what was searched so far is stored, and its snapshots need their links recorded.
        await store.SaveReviewVideosAsync(link.Id, ReviewVideos(link, videos, run.Matches), cancellationToken);
        if (retryAfter is not null)
        {
            return await FinishAsync(run, SyncRunOutcome.RateLimited, cancellationToken, retryAfter: retryAfter);
        }

        var trackUris = await spotifyPlaylists.GetTrackUrisAsync(link.SpotifyPlaylistId, cancellationToken);
        if (!trackUris.IsSuccess)
        {
            return await FinishAsync(run, trackUris, cancellationToken);
        }

        var plan = link.PlanAdditions(run.Entries, run.Matches, trackUris.Value.Select(SpotifyTrackUri.ToId).OfType<string>());
        if (plan.AlreadyInPlaylist.Count > 0)
        {
            await MarkSyncedAsync(link, plan.AlreadyInPlaylist, cancellationToken);
        }

        // One request per batch, recorded as soon as Spotify confirms it: a later batch that fails leaves the earlier
        // ones counted, and the next run reads the playlist back before adding anything.
        foreach (var batch in plan.ToAdd.Chunk(SpotifyTrackUri.MaxPerAddRequest))
        {
            var added = await spotifyPlaylists.AddTracksAsync(
                link.SpotifyPlaylistId,
                [.. batch.Select(addition => SpotifyTrackUri.FromId(addition.SpotifyTrackId))],
                cancellationToken);
            if (!added.IsSuccess)
            {
                return await FinishAsync(run, added, cancellationToken);
            }

            await MarkSyncedAsync(link, [.. batch.SelectMany(addition => addition.VideoIds)], cancellationToken);
            run.Added += batch.Length;
        }

        return await FinishAsync(run, SyncRunOutcome.Completed, cancellationToken);
    }

    private async Task<TimeSpan?> SearchUnmatchedAsync(
        Guid linkId,
        IReadOnlyList<YouTubeVideo> videos,
        Dictionary<string, VideoMatch> matches,
        CancellationToken cancellationToken)
    {
        // Each video is searched once ever: a stored match, whatever its status, is not searched again, except one
        // awaiting review that was stored without the snapshot the owner needs to decide.
        var toSearch = videos
            .Where(video => video.Availability == VideoAvailability.Available
                && (!matches.TryGetValue(video.VideoId, out var stored) || stored.IsSearchedAgain))
            .DistinctBy(video => video.VideoId, StringComparer.Ordinal)
            .ToList();

        return await search.SearchAsync(
            toSearch,
            async (found, token) =>
            {
                var match = ToVideoMatch(found);
                await store.AddMatchAsync(match, new LinkPosition(linkId, found.Video.Position), token);
                matches[match.VideoId] = match;
            },
            cancellationToken);
    }

    private VideoMatch ToVideoMatch(FoundVideo found)
    {
        var videoId = found.Video.VideoId;
        var now = timeProvider.GetUtcNow();

        return found.Search.Match!.Status switch
        {
            MatchStatus.Matched => VideoMatch.Matched(videoId, found.Search.Track!.Id, now),
            MatchStatus.Ambiguous => VideoMatch.NeedsReview(videoId, ToReviewSnapshot(found), now),
            _ => VideoMatch.NotFound(videoId, now),
        };
    }

    // Exactly what the review screen shows: no album, images or popularity.
    private static ReviewSnapshot ToReviewSnapshot(FoundVideo found)
    {
        var track = found.Search.Track ?? throw new InvalidOperationException("An ambiguous match has a best candidate.");
        return new ReviewSnapshot(
            found.Video.Title,
            found.Video.ChannelTitle,
            new ReviewCandidate(track.Id, track.Name, track.Artists, track.Duration));
    }

    /// <summary>
    /// The link's videos whose stored match it still needs although it has not synced them: awaiting review, or
    /// accepted by the owner and not added by this link yet. Each with its first position in the playlist.
    /// </summary>
    private static Dictionary<string, int> ReviewVideos(PlaylistLink link, IReadOnlyList<YouTubeVideo> videos, Dictionary<string, VideoMatch> matches)
    {
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var video in videos)
        {
            if (video.Availability == VideoAvailability.Available
                && matches.TryGetValue(video.VideoId, out var match)
                && (match.AwaitsReview
                    || (match.Status == VideoMatchStatus.Matched && match.ResolvedByOwner && !link.SyncedVideoIds.Contains(video.VideoId))))
            {
                positions.TryAdd(video.VideoId, video.Position);
            }
        }

        return positions;
    }

    private async Task MarkSyncedAsync(PlaylistLink link, IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        await store.AddSyncedVideosAsync(link.Id, videoIds, timeProvider.GetUtcNow(), cancellationToken);
        link.MarkSynced(videoIds);
    }

    private Task<PlaylistSyncResult> FinishAsync<T>(Run run, SpotifyPlaylistResult<T> failure, CancellationToken cancellationToken)
        where T : class =>
        failure.Error switch
        {
            SpotifyPlaylistError.NotConnected => FinishAsync(run, SyncRunOutcome.NotConnected, cancellationToken),
            SpotifyPlaylistError.ReconnectRequired => FinishAsync(run, SyncRunOutcome.ReconnectRequired, cancellationToken),
            SpotifyPlaylistError.NotFound => FinishAsync(run, SyncRunOutcome.SpotifyPlaylistMissing, cancellationToken),
            SpotifyPlaylistError.Forbidden => FinishAsync(run, SyncRunOutcome.SpotifyPlaylistForbidden, cancellationToken),
            SpotifyPlaylistError.RateLimited => FinishAsync(run, SyncRunOutcome.RateLimited, cancellationToken, retryAfter: failure.RetryAfter),
            _ => throw new ArgumentException($"Not a failure: {failure}.", nameof(failure)),
        };

    private async Task<PlaylistSyncResult> FinishAsync(
        Run run,
        SyncRunOutcome outcome,
        CancellationToken cancellationToken,
        TimeSpan? retryAfter = null,
        YouTubeError? youTubeError = null)
    {
        var counts = run.Entries is null ? null : SyncCounts.Of(run.Entries, run.Matches, run.Added);
        var summary = new SyncRunSummary(run.StartedAt, timeProvider.GetUtcNow(), outcome, counts);

        await store.SaveLastRunAsync(run.Link.Id, summary, cancellationToken);
        run.Link.RecordRun(summary);
        return PlaylistSyncResult.Ran(summary, retryAfter, youTubeError);
    }

    private sealed class Run(PlaylistLink link, DateTimeOffset startedAt)
    {
        public PlaylistLink Link { get; } = link;

        public DateTimeOffset StartedAt { get; } = startedAt;

        /// <summary>Null until the YouTube playlist has been read.</summary>
        public IReadOnlyList<PlaylistEntry>? Entries { get; set; }

        public Dictionary<string, VideoMatch> Matches { get; set; } = new(StringComparer.Ordinal);

        public int Added { get; set; }
    }
}
