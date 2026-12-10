using Syncify.Application.Sync;

namespace Syncify.Application.Tests.Sync;

public sealed class SyncQueueTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();

    private readonly SyncQueue queue = new();

    [Fact]
    public void GetState_NothingQueued_IsIdle()
    {
        queue.GetState(A).ShouldBe(SyncJobState.Idle);
    }

    [Fact]
    public async Task TryEnqueue_ThroughItsLife_IsRefusedWhileQueuedOrRunning()
    {
        queue.TryEnqueue(A).ShouldBe(SyncEnqueueResult.Queued);
        queue.GetState(A).ShouldBe(SyncJobState.Queued);
        queue.TryEnqueue(A).ShouldBe(SyncEnqueueResult.AlreadyQueued);

        (await queue.StartNextAsync(CancellationToken.None)).ShouldBe(A);
        queue.GetState(A).ShouldBe(SyncJobState.Running);
        queue.TryEnqueue(A).ShouldBe(SyncEnqueueResult.AlreadyRunning);

        queue.Finish(A);
        queue.GetState(A).ShouldBe(SyncJobState.Idle);
        queue.TryEnqueue(A).ShouldBe(SyncEnqueueResult.Queued);
    }

    [Fact]
    public async Task StartNextAsync_JobRemovedWhileQueued_SkipsIt()
    {
        queue.TryEnqueue(A);
        queue.TryEnqueue(B);

        queue.Remove(A);

        queue.GetState(A).ShouldBe(SyncJobState.Idle);
        (await queue.StartNextAsync(CancellationToken.None)).ShouldBe(B);
    }

    [Fact]
    public async Task StartNextAsync_JobRemovedAndQueuedAgain_RunsItOnce()
    {
        queue.TryEnqueue(A);
        queue.Remove(A);
        queue.TryEnqueue(A);
        queue.TryEnqueue(B);

        (await queue.StartNextAsync(CancellationToken.None)).ShouldBe(A);
        queue.Finish(A);
        (await queue.StartNextAsync(CancellationToken.None)).ShouldBe(B);
    }

    [Fact]
    public async Task Clear_OneRunningOneQueued_DropsOnlyTheQueuedOne()
    {
        queue.TryEnqueue(A);
        queue.TryEnqueue(B);
        await queue.StartNextAsync(CancellationToken.None);

        queue.Clear();

        queue.GetState(A).ShouldBe(SyncJobState.Running);
        queue.GetState(B).ShouldBe(SyncJobState.Idle);
        var next = queue.StartNextAsync(CancellationToken.None);

        // B's entry is still in the channel but no longer queued, so nothing is ready to start.
        next.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task Remove_JobRunning_LeavesItRunning()
    {
        queue.TryEnqueue(A);
        await queue.StartNextAsync(CancellationToken.None);

        queue.Remove(A);

        queue.GetState(A).ShouldBe(SyncJobState.Running);
    }

    [Fact]
    public async Task StartNextAsync_Cancelled_Throws()
    {
        using var cancellation = new CancellationTokenSource();
        var next = queue.StartNextAsync(cancellation.Token);

        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => next);
    }
}
