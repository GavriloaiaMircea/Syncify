using Syncify.Application.Review;
using Syncify.Application.Sync;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Application.Tests.Fakes;

/// <summary>
/// An in-memory store with the same rules as the database: one link per YouTube playlist, matches never overwritten
/// except one stored without its review snapshot, and snapshots kept only while some link has them as a review video.
/// A review snapshot is the <see cref="VideoMatch.Review"/> of the stored match.
/// </summary>
internal sealed class FakePlaylistSyncStore : IPlaylistSyncStore
{
    private readonly Lock gate = new();

    public Dictionary<Guid, (YouTubePlaylistId YouTube, string Spotify, DateTimeOffset CreatedAt)> Links { get; } = [];

    public Dictionary<Guid, HashSet<string>> SyncedVideos { get; } = [];

    /// <summary>Per link, its review videos and their positions.</summary>
    public Dictionary<Guid, Dictionary<string, int>> ReviewVideos { get; } = [];

    public Dictionary<Guid, SyncRunSummary> LastRuns { get; } = [];

    public Dictionary<Guid, DateTimeOffset?> RetryNotBefore { get; } = [];

    public Dictionary<string, VideoMatch> Matches { get; } = new(StringComparer.Ordinal);

    public int DeleteAllCalls { get; private set; }

    /// <summary>Runs before <see cref="DeleteAllAsync"/> deletes anything, e.g. to see what was still running.</summary>
    public Action? BeforeDeleteAll { get; set; }

    public IEnumerable<ReviewSnapshot> Snapshots
    {
        get
        {
            lock (gate)
            {
                return [.. Matches.Values.Select(match => match.Review).OfType<ReviewSnapshot>()];
            }
        }
    }

    public Task<PlaylistLink?> GetLinkAsync(Guid linkId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            return Task.FromResult(Links.ContainsKey(linkId) ? Read(linkId) : null);
        }
    }

    public Task<PlaylistLink?> FindLinkAsync(YouTubePlaylistId youTubePlaylistId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var id = Links.Where(link => link.Value.YouTube == youTubePlaylistId).Select(link => (Guid?)link.Key).FirstOrDefault();
            return Task.FromResult(id is { } found ? Read(found) : null);
        }
    }

    public Task<IReadOnlyList<PlaylistLink>> ListLinksAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyList<PlaylistLink> links = [.. OrderedLinkIds().Select(Read)];
            return Task.FromResult(links);
        }
    }

    public Task AddLinkAsync(PlaylistLink link, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (Links.Values.Any(existing => existing.YouTube == link.YouTubePlaylistId))
            {
                throw new InvalidOperationException("Unique index violated: the YouTube playlist is linked already.");
            }

            Links[link.Id] = (link.YouTubePlaylistId, link.SpotifyPlaylistId, link.CreatedAt);
            SyncedVideos[link.Id] = [.. link.SyncedVideoIds];
            ReviewVideos[link.Id] = new(StringComparer.Ordinal);
        }

        return Task.CompletedTask;
    }

    public Task AddSyncedVideosAsync(Guid linkId, IReadOnlyCollection<string> videoIds, DateTimeOffset syncedAt, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            SyncedVideos[linkId].UnionWith(videoIds);
            foreach (var videoId in videoIds)
            {
                ReviewVideos[linkId].Remove(videoId);
            }
        }

        return Task.CompletedTask;
    }

    public Task SaveLastRunAsync(Guid linkId, SyncRunSummary summary, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            LastRuns[linkId] = summary;
        }

        return Task.CompletedTask;
    }

    public Task SaveRetryNotBeforeAsync(Guid linkId, DateTimeOffset? retryNotBefore, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (Links.ContainsKey(linkId))
            {
                RetryNotBefore[linkId] = retryNotBefore;
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, VideoMatch>> GetMatchesAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            IReadOnlyDictionary<string, VideoMatch> found = videoIds
                .Where(Matches.ContainsKey)
                .ToDictionary(videoId => videoId, videoId => Matches[videoId], StringComparer.Ordinal);
            return Task.FromResult(found);
        }
    }

    public Task AddMatchAsync(VideoMatch match, LinkPosition foundIn, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (Matches.TryGetValue(match.VideoId, out var stored) && !stored.IsSearchedAgain)
            {
                return Task.CompletedTask;
            }

            Matches[match.VideoId] = match;
            if (match.Review is not null)
            {
                ReviewVideos[foundIn.LinkId][match.VideoId] = foundIn.Position;
            }
        }

        return Task.CompletedTask;
    }

    public Task SaveReviewVideosAsync(Guid linkId, IReadOnlyDictionary<string, int> positions, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            ReviewVideos[linkId] = positions
                .Where(entry => Matches.TryGetValue(entry.Key, out var match)
                    && (match.AwaitsReview
                        || (match.Status == VideoMatchStatus.Matched && match.ResolvedByOwner && !SyncedVideos[linkId].Contains(entry.Key))))
                .ToDictionary(StringComparer.Ordinal);
            DeleteUnneededSnapshots();
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PendingReview>> ListReviewsAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var linkOrder = OrderedLinkIds().ToList();
            IReadOnlyList<PendingReview> reviews =
            [
                .. Matches.Values
                    .Where(match => match.AwaitsReview)
                    .Select(match => new PendingReview(
                        match.VideoId,
                        match.Review!,
                        match.MatchedAt,
                        [
                            .. linkOrder
                                .Where(linkId => ReviewVideos[linkId].ContainsKey(match.VideoId))
                                .Select(linkId => new ReviewPlacement(linkId, Links[linkId].YouTube, ReviewVideos[linkId][match.VideoId])),
                        ]))
                    .OrderBy(review => review.Playlists.Count == 0 ? int.MaxValue : linkOrder.IndexOf(review.Playlists[0].LinkId))
                    .ThenBy(review => review.Playlists.Count == 0 ? int.MaxValue : review.Playlists[0].Position)
                    .ThenBy(review => review.FoundAt)
                    .ThenBy(review => review.VideoId, StringComparer.Ordinal),
            ];
            return Task.FromResult(reviews);
        }
    }

    public Task<bool> ResolveReviewAsync(VideoMatch resolved, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!Matches.TryGetValue(resolved.VideoId, out var stored) || !stored.AwaitsReview)
            {
                return Task.FromResult(false);
            }

            Matches[resolved.VideoId] = resolved;
            if (resolved.Status != VideoMatchStatus.Matched)
            {
                foreach (var videos in ReviewVideos.Values)
                {
                    videos.Remove(resolved.VideoId);
                }
            }

            return Task.FromResult(true);
        }
    }

    public Task<bool> DeleteLinkAsync(Guid linkId, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!Links.Remove(linkId))
            {
                return Task.FromResult(false);
            }

            SyncedVideos.Remove(linkId);
            ReviewVideos.Remove(linkId);
            LastRuns.Remove(linkId);
            RetryNotBefore.Remove(linkId);
            var stillNeeded = SyncedVideos.Values.SelectMany(videos => videos)
                .Concat(ReviewVideos.Values.SelectMany(videos => videos.Keys))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var orphan in Matches.Values.Where(match => match.SpotifyTrackId is not null && !stillNeeded.Contains(match.VideoId)).ToList())
            {
                Matches.Remove(orphan.VideoId);
            }

            DeleteUnneededSnapshots();
            return Task.FromResult(true);
        }
    }

    public Task DeleteAllAsync(CancellationToken cancellationToken)
    {
        BeforeDeleteAll?.Invoke();
        lock (gate)
        {
            Links.Clear();
            SyncedVideos.Clear();
            ReviewVideos.Clear();
            LastRuns.Clear();
            RetryNotBefore.Clear();
            Matches.Clear();
            DeleteAllCalls++;
        }

        return Task.CompletedTask;
    }

    private void DeleteUnneededSnapshots()
    {
        var needed = ReviewVideos.Values.SelectMany(videos => videos.Keys).ToHashSet(StringComparer.Ordinal);
        foreach (var match in Matches.Values.Where(match => match.Review is not null && !needed.Contains(match.VideoId)).ToList())
        {
            Matches[match.VideoId] = VideoMatch.Restore(match.VideoId, match.Status, match.SpotifyTrackId, match.MatchedAt, match.ResolvedByOwner);
        }
    }

    private IEnumerable<Guid> OrderedLinkIds() => Links.OrderBy(link => link.Value.CreatedAt).ThenBy(link => link.Key).Select(link => link.Key);

    private PlaylistLink Read(Guid id)
    {
        var (youTube, spotify, createdAt) = Links[id];
        return PlaylistLink.Restore(
            id, youTube, spotify, createdAt, SyncedVideos[id], LastRuns.GetValueOrDefault(id), RetryNotBefore.GetValueOrDefault(id));
    }
}
