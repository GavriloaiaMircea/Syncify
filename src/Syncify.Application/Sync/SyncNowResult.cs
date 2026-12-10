namespace Syncify.Application.Sync;

public sealed record SyncNowResult(SyncNowStatus Status, DateTimeOffset? RetryNotBefore = null)
{
    public static SyncNowResult Queued { get; } = new(SyncNowStatus.Queued);

    public static SyncNowResult LinkNotFound { get; } = new(SyncNowStatus.LinkNotFound);

    public static SyncNowResult NotConnected { get; } = new(SyncNowStatus.NotConnected);

    public static SyncNowResult AlreadyQueued { get; } = new(SyncNowStatus.AlreadyQueued);

    public static SyncNowResult AlreadyRunning { get; } = new(SyncNowStatus.AlreadyRunning);

    public static SyncNowResult RetryLater(DateTimeOffset retryNotBefore) => new(SyncNowStatus.RetryLater, retryNotBefore);
}

public enum SyncNowStatus
{
    Queued,
    LinkNotFound,
    NotConnected,
    AlreadyQueued,
    AlreadyRunning,

    /// <summary>Spotify rate limited the last run; <see cref="SyncNowResult.RetryNotBefore"/> says when it may run again.</summary>
    RetryLater,
}
