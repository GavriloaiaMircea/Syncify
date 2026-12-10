namespace Syncify.Application.Sync;

/// <summary>
/// Keeps work on playlist links from overlapping: one job per key at a time, and none while a disconnect deletes the
/// sync data. In memory: Syncify runs as a single instance.
/// </summary>
public sealed class SyncLeases
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, SyncLease> held = new(StringComparer.Ordinal);
    private int blocks;

    public static string SyncKey(Guid linkId) => $"sync:{linkId:N}";

    public static string LinkKey(string youTubePlaylistId) => $"link:{youTubePlaylistId}";

    /// <summary>Takes the lease for <paramref name="key"/> if nobody holds it and no disconnect is under way.</summary>
    public SyncLeaseAttempt TryAcquire(string key, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (blocks > 0)
            {
                return new SyncLeaseAttempt(null, SyncLeaseRefusal.Blocked);
            }

            if (held.ContainsKey(key))
            {
                return new SyncLeaseAttempt(null, SyncLeaseRefusal.AlreadyHeld);
            }

            var lease = new SyncLease(key, cancellationToken, Release);
            held[key] = lease;
            return new SyncLeaseAttempt(lease, SyncLeaseRefusal.None);
        }
    }

    /// <summary>Waits for the lease for <paramref name="key"/>. Null when a disconnect is under way.</summary>
    public async Task<SyncLease?> AcquireAsync(string key, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task holderReleased;
            lock (gate)
            {
                if (blocks > 0)
                {
                    return null;
                }

                if (!held.TryGetValue(key, out var holder))
                {
                    var lease = new SyncLease(key, cancellationToken, Release);
                    held[key] = lease;
                    return lease;
                }

                holderReleased = holder.Released;
            }

            await holderReleased.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Takes the lease for <paramref name="key"/>, stopping the job that holds it and waiting for it to let go. Null
    /// when a disconnect is under way.
    /// </summary>
    public async Task<SyncLease?> TakeOverAsync(string key, CancellationToken cancellationToken)
    {
        while (true)
        {
            SyncLease holder;
            lock (gate)
            {
                if (blocks > 0)
                {
                    return null;
                }

                if (!held.TryGetValue(key, out var current))
                {
                    var lease = new SyncLease(key, cancellationToken, Release);
                    held[key] = lease;
                    return lease;
                }

                holder = current;
            }

            // Outside the lock: cancelling runs the holder's callbacks, which may release it.
            holder.Stop();
            await holder.Released.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Refuses new leases until the result is disposed, stops every job that holds one, and waits for them to let go.
    /// </summary>
    public async Task<IDisposable> BlockAsync(CancellationToken cancellationToken)
    {
        List<SyncLease> running;
        lock (gate)
        {
            blocks++;
            running = [.. held.Values];
        }

        var block = new Block(this);
        try
        {
            foreach (var lease in running)
            {
                lease.Stop();
            }

            await Task.WhenAll(running.Select(lease => lease.Released)).WaitAsync(cancellationToken);
            return block;
        }
        catch
        {
            block.Dispose();
            throw;
        }
    }

    private void Release(SyncLease lease)
    {
        lock (gate)
        {
            if (held.TryGetValue(lease.Key, out var current) && ReferenceEquals(current, lease))
            {
                held.Remove(lease.Key);
            }
        }
    }

    private void Unblock()
    {
        lock (gate)
        {
            blocks--;
        }
    }

    private sealed class Block(SyncLeases leases) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                leases.Unblock();
            }
        }
    }
}
