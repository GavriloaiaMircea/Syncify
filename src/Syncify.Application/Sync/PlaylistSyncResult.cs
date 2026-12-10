using Syncify.Application.YouTube;
using Syncify.Domain.Sync;

namespace Syncify.Application.Sync;

/// <summary>How a sync request ended. <see cref="Summary"/> is the run summary stored on the link, when a run happened.</summary>
public sealed record PlaylistSyncResult
{
    private PlaylistSyncResult(PlaylistSyncStatus status, SyncRunSummary? summary, TimeSpan? retryAfter, YouTubeError? youTubeError)
    {
        Status = status;
        Summary = summary;
        RetryAfter = retryAfter;
        YouTubeError = youTubeError;
    }

    public PlaylistSyncStatus Status { get; }

    public SyncRunSummary? Summary { get; }

    /// <summary>Set when <see cref="Status"/> is <see cref="PlaylistSyncStatus.RateLimited"/>.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>Set when <see cref="Status"/> is <see cref="PlaylistSyncStatus.YouTubeFailed"/>.</summary>
    public YouTubeError? YouTubeError { get; }

    public static PlaylistSyncResult LinkNotFound { get; } = new(PlaylistSyncStatus.LinkNotFound, null, null, null);

    public static PlaylistSyncResult AlreadyRunning { get; } = new(PlaylistSyncStatus.AlreadyRunning, null, null, null);

    /// <summary>A disconnect or an unlink stopped the run or came first; the link and its data are deleted.</summary>
    public static PlaylistSyncResult Disconnected { get; } = new(PlaylistSyncStatus.NotConnected, null, null, null);

    public static PlaylistSyncResult Ran(SyncRunSummary summary, TimeSpan? retryAfter = null, YouTubeError? youTubeError = null)
    {
        ArgumentNullException.ThrowIfNull(summary);
        var status = summary.Outcome switch
        {
            SyncRunOutcome.Completed => PlaylistSyncStatus.Completed,
            SyncRunOutcome.RateLimited => PlaylistSyncStatus.RateLimited,
            SyncRunOutcome.YouTubeFailed => PlaylistSyncStatus.YouTubeFailed,
            SyncRunOutcome.SpotifyPlaylistMissing => PlaylistSyncStatus.SpotifyPlaylistMissing,
            SyncRunOutcome.SpotifyPlaylistForbidden => PlaylistSyncStatus.SpotifyPlaylistForbidden,
            SyncRunOutcome.NotConnected => PlaylistSyncStatus.NotConnected,
            SyncRunOutcome.ReconnectRequired => PlaylistSyncStatus.ReconnectRequired,
            _ => throw new ArgumentOutOfRangeException(nameof(summary), summary.Outcome, "Unknown outcome."),
        };

        if ((status == PlaylistSyncStatus.RateLimited) != retryAfter.HasValue
            || (status == PlaylistSyncStatus.YouTubeFailed) != youTubeError.HasValue)
        {
            throw new ArgumentException("A rate limit needs its wait and a YouTube failure its error, and nothing else either.");
        }

        return new PlaylistSyncResult(status, summary, retryAfter, youTubeError);
    }
}

public enum PlaylistSyncStatus
{
    Completed,

    /// <summary>Spotify rate limited the run; the matches and adds made so far are kept and the next run resumes.</summary>
    RateLimited,

    /// <summary>The YouTube playlist could not be read (private, deleted, quota); see <see cref="PlaylistSyncResult.YouTubeError"/>.</summary>
    YouTubeFailed,

    /// <summary>The owner deleted the Spotify playlist. It is not recreated automatically.</summary>
    SpotifyPlaylistMissing,

    /// <summary>The connected account may not read or change the Spotify playlist.</summary>
    SpotifyPlaylistForbidden,

    NotConnected,
    ReconnectRequired,

    /// <summary>A sync of the same link is running; this request did nothing.</summary>
    AlreadyRunning,

    LinkNotFound,
}
