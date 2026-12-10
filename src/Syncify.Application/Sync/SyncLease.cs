namespace Syncify.Application.Sync;

/// <summary>
/// The right to work on one playlist link until disposed. <see cref="Token"/> is cancelled when the caller gives up,
/// when a disconnect stops every running job, or when an unlink stops the job of its link.
/// </summary>
public sealed class SyncLease : IDisposable
{
    private readonly CancellationTokenSource stop;
    private readonly CancellationTokenSource linked;
    private readonly Action<SyncLease> release;
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int disposed;

    internal SyncLease(string key, CancellationToken cancellationToken, Action<SyncLease> release)
    {
        Key = key;
        this.release = release;
        stop = new CancellationTokenSource();
        linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stop.Token);
    }

    public string Key { get; }

    public CancellationToken Token => linked.Token;

    /// <summary>True when a disconnect or an unlink stopped the job, as opposed to the caller giving up.</summary>
    public bool WasStopped => stop.IsCancellationRequested;

    internal Task Released => released.Task;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1)
        {
            return;
        }

        release(this);
        linked.Dispose();
        stop.Dispose();
        released.TrySetResult();
    }

    internal void Stop()
    {
        try
        {
            stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Released while the disconnect was collecting the leases: nothing left to stop.
        }
    }
}
