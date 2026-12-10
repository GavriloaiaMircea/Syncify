using Microsoft.Extensions.Logging;
using Syncify.Domain.Sync;

namespace Syncify.Application.Sync;

/// <summary>
/// A queued "Sync now": runs <see cref="PlaylistSyncService"/>, stores when the link may run again after a rate limit,
/// and records an unexpected error as a <see cref="SyncRunOutcome.Failed"/> run.
/// </summary>
public sealed class PlaylistSyncJob(
    PlaylistSyncService sync,
    IPlaylistSyncStore store,
    TimeProvider timeProvider,
    ILogger<PlaylistSyncJob> logger) : ISyncJob
{
    public async Task RunAsync(Guid linkId, CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        PlaylistSyncResult result;
        try
        {
            result = await sync.SyncAsync(linkId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            SyncLog.JobFailed(logger, linkId, exception);

            // Not the job's token: the run is over either way, and its record should not be lost to a shutdown.
            var summary = new SyncRunSummary(startedAt, timeProvider.GetUtcNow(), SyncRunOutcome.Failed, Counts: null);
            await store.SaveLastRunAsync(linkId, summary, CancellationToken.None);
            await store.SaveRetryNotBeforeAsync(linkId, null, CancellationToken.None);
            return;
        }

        if (result.Summary is null)
        {
            // No run happened (link gone, disconnect, already running): nothing to record.
            return;
        }

        var retryNotBefore = result.RetryAfter is { } wait ? timeProvider.GetUtcNow() + wait : (DateTimeOffset?)null;
        await store.SaveRetryNotBeforeAsync(linkId, retryNotBefore, CancellationToken.None);
    }
}
