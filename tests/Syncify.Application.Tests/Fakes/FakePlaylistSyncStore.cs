using Syncify.Application.Sync;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Application.Tests.Fakes;

/// <summary>An in-memory store with the same rules as the database: one link per YouTube playlist, matches never overwritten.</summary>
internal sealed class FakePlaylistSyncStore : IPlaylistSyncStore
{
    private readonly Lock gate = new();

    public Dictionary<Guid, (YouTubePlaylistId YouTube, string Spotify, DateTimeOffset CreatedAt)> Links { get; } = [];

    public Dictionary<Guid, HashSet<string>> SyncedVideos { get; } = [];

    public Dictionary<Guid, SyncRunSummary> LastRuns { get; } = [];

    public Dictionary<Guid, DateTimeOffset?> RetryNotBefore { get; } = [];

    public Dictionary<string, VideoMatch> Matches { get; } = new(StringComparer.Ordinal);

    public int DeleteAllCalls { get; private set; }

    /// <summary>Runs before <see cref="DeleteAllAsync"/> deletes anything, e.g. to see what was still running.</summary>
    public Action? BeforeDeleteAll { get; set; }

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
            IReadOnlyList<PlaylistLink> links = [.. Links.OrderBy(link => link.Value.CreatedAt).Select(link => Read(link.Key))];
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
        }

        return Task.CompletedTask;
    }

    public Task AddSyncedVideosAsync(Guid linkId, IReadOnlyCollection<string> videoIds, DateTimeOffset syncedAt, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            SyncedVideos[linkId].UnionWith(videoIds);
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

    public Task AddMatchAsync(VideoMatch match, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            Matches.TryAdd(match.VideoId, match);
        }

        return Task.CompletedTask;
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
            LastRuns.Remove(linkId);
            RetryNotBefore.Remove(linkId);
            var stillSynced = SyncedVideos.Values.SelectMany(videos => videos).ToHashSet(StringComparer.Ordinal);
            foreach (var orphan in Matches.Values.Where(match => match.SpotifyTrackId is not null && !stillSynced.Contains(match.VideoId)).ToList())
            {
                Matches.Remove(orphan.VideoId);
            }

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
            LastRuns.Clear();
            RetryNotBefore.Clear();
            Matches.Clear();
            DeleteAllCalls++;
        }

        return Task.CompletedTask;
    }

    private PlaylistLink Read(Guid id)
    {
        var (youTube, spotify, createdAt) = Links[id];
        return PlaylistLink.Restore(
            id, youTube, spotify, createdAt, SyncedVideos[id], LastRuns.GetValueOrDefault(id), RetryNotBefore.GetValueOrDefault(id));
    }
}
