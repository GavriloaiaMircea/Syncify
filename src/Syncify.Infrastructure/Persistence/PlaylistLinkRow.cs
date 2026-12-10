using Syncify.Domain.Sync;

namespace Syncify.Infrastructure.Persistence;

/// <summary>How a <see cref="PlaylistLink"/> is stored. The last run's summary is flattened into nullable columns.</summary>
internal sealed class PlaylistLinkRow
{
    public Guid Id { get; set; }

    public required string YouTubePlaylistId { get; set; }

    public required string SpotifyPlaylistId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? LastRunStartedAt { get; set; }

    public DateTimeOffset? LastRunFinishedAt { get; set; }

    public SyncRunOutcome? LastRunOutcome { get; set; }

    public int? LastRunAdded { get; set; }

    public int? LastRunMatched { get; set; }

    public int? LastRunNeedsReview { get; set; }

    public int? LastRunNotFound { get; set; }

    public int? LastRunUnavailable { get; set; }

    public int? LastRunStillToSearch { get; set; }

    public DateTimeOffset? RetryNotBefore { get; set; }

    public List<PlaylistLinkVideoRow> SyncedVideos { get; set; } = [];
}
