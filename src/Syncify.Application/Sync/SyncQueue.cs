using System.Threading.Channels;

namespace Syncify.Application.Sync;

/// <summary>
/// The "Sync now" requests waiting for <see cref="SyncRunner"/>, and the state of each link's job. In memory only:
/// Syncify runs as a single instance, and a job dropped at shutdown is simply requested again (the sync resumes).
/// </summary>
public sealed class SyncQueue
{
    private readonly Lock gate = new();
    private readonly Dictionary<Guid, SyncJobState> states = [];

    // May hold IDs whose job was removed since, or queued twice after a removal: a job runs only while its state is
    // Queued, so those entries are skipped.
    private readonly Channel<Guid> pending = Channel.CreateUnbounded<Guid>(new UnboundedChannelOptions { SingleReader = true });

    public SyncJobState GetState(Guid linkId)
    {
        lock (gate)
        {
            return states.GetValueOrDefault(linkId, SyncJobState.Idle);
        }
    }

    /// <summary>Queues a sync of the link unless one is queued or running already.</summary>
    public SyncEnqueueResult TryEnqueue(Guid linkId)
    {
        lock (gate)
        {
            switch (states.GetValueOrDefault(linkId, SyncJobState.Idle))
            {
                case SyncJobState.Queued:
                    return SyncEnqueueResult.AlreadyQueued;
                case SyncJobState.Running:
                    return SyncEnqueueResult.AlreadyRunning;
            }

            states[linkId] = SyncJobState.Queued;
            pending.Writer.TryWrite(linkId);
            return SyncEnqueueResult.Queued;
        }
    }

    /// <summary>Waits for the next queued job and marks it running. Only <see cref="SyncRunner"/> calls this.</summary>
    public async Task<Guid> StartNextAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var linkId = await pending.Reader.ReadAsync(cancellationToken);
            lock (gate)
            {
                if (states.GetValueOrDefault(linkId) == SyncJobState.Queued)
                {
                    states[linkId] = SyncJobState.Running;
                    return linkId;
                }
            }
        }
    }

    /// <summary>Marks the running job of the link as done.</summary>
    public void Finish(Guid linkId)
    {
        lock (gate)
        {
            if (states.GetValueOrDefault(linkId) == SyncJobState.Running)
            {
                states.Remove(linkId);
            }
        }
    }

    /// <summary>Drops the link's job if it is queued. A running job is left alone: stop it with its lease.</summary>
    public void Remove(Guid linkId)
    {
        lock (gate)
        {
            if (states.GetValueOrDefault(linkId) == SyncJobState.Queued)
            {
                states.Remove(linkId);
            }
        }
    }

    /// <summary>Drops every queued job. A running job is left alone: stop it with its lease.</summary>
    public void Clear()
    {
        lock (gate)
        {
            foreach (var linkId in states.Where(state => state.Value == SyncJobState.Queued).Select(state => state.Key).ToList())
            {
                states.Remove(linkId);
            }
        }
    }
}

public enum SyncJobState
{
    Idle,
    Queued,
    Running,
}

public enum SyncEnqueueResult
{
    Queued,
    AlreadyQueued,
    AlreadyRunning,
}
