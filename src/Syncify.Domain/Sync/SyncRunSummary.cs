namespace Syncify.Domain.Sync;

/// <param name="Counts">Null when the run ended before the source playlist was read.</param>
public sealed record SyncRunSummary(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, SyncRunOutcome Outcome, SyncCounts? Counts);

public enum SyncRunOutcome
{
    Completed,

    /// <summary>Spotify rate limited the run; what was searched or added is kept and the next run goes on from there.</summary>
    RateLimited,

    /// <summary>The YouTube playlist could not be read, e.g. it was made private or deleted.</summary>
    YouTubeFailed,

    /// <summary>The Spotify playlist is gone. It is not recreated automatically.</summary>
    SpotifyPlaylistMissing,

    /// <summary>The connected account may not read or change the Spotify playlist, e.g. another account is connected now.</summary>
    SpotifyPlaylistForbidden,

    NotConnected,
    ReconnectRequired,

    /// <summary>The run stopped on an unexpected error (a bug or an infrastructure failure); the API log has the details.</summary>
    Failed,
}
