using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Syncify.Application.Sync;

/// <summary>
/// Runs the queued syncs one at a time, each in a DI scope of its own, so no two jobs (or a job and a request) share a
/// DbContext. One at a time also keeps the jobs from competing for the app-wide Spotify search pace.
/// </summary>
public sealed class SyncRunner(SyncQueue queue, IServiceScopeFactory scopes, ILogger<SyncRunner> logger)
{
    /// <summary>
    /// Works through the queue until <paramref name="stoppingToken"/> is cancelled, which also cancels the running job
    /// and drops the queued ones. Nothing is resumed on the next start: the owner asks again, and the sync resumes.
    /// </summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                var linkId = await queue.StartNextAsync(stoppingToken);
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ISyncJob>().RunAsync(linkId, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // The job records its own errors; this is one it could not record. The next job still runs.
                    SyncLog.RunnerFailed(logger, linkId, exception);
                }
                finally
                {
                    queue.Finish(linkId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        finally
        {
            queue.Clear();
        }
    }
}
