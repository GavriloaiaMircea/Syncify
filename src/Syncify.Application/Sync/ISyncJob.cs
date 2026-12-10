namespace Syncify.Application.Sync;

/// <summary>One queued sync, run by <see cref="SyncRunner"/> in a DI scope of its own.</summary>
public interface ISyncJob
{
    /// <summary>
    /// Syncs the link and records how it ended, an unexpected error included. Throws when
    /// <paramref name="cancellationToken"/> is cancelled, or when even recording the error fails.
    /// </summary>
    Task RunAsync(Guid linkId, CancellationToken cancellationToken);
}
