using Syncify.Application.Sync;

namespace Syncify.Application.Tests.Sync;

public sealed class SyncLeasesTests
{
    private readonly SyncLeases leases = new();

    [Fact]
    public void TryAcquire_KeyHeld_IsRefusedUntilReleased()
    {
        var first = leases.TryAcquire("a", CancellationToken.None);

        var second = leases.TryAcquire("a", CancellationToken.None);
        var other = leases.TryAcquire("b", CancellationToken.None);

        first.IsAcquired.ShouldBeTrue();
        second.Refusal.ShouldBe(SyncLeaseRefusal.AlreadyHeld);
        other.IsAcquired.ShouldBeTrue();

        first.Lease!.Dispose();
        using var third = leases.TryAcquire("a", CancellationToken.None).Lease;
        third.ShouldNotBeNull();
        other.Lease!.Dispose();
    }

    [Fact]
    public async Task AcquireAsync_KeyHeld_WaitsForTheRelease()
    {
        var first = leases.TryAcquire("a", CancellationToken.None).Lease!;

        var waiting = leases.AcquireAsync("a", CancellationToken.None);
        await Task.Delay(50);
        waiting.IsCompleted.ShouldBeFalse();

        first.Dispose();
        using var second = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        second.ShouldNotBeNull();
    }

    [Fact]
    public async Task BlockAsync_LeasesHeld_StopsThemWaitsForThemAndRefusesNewOnesUntilDisposed()
    {
        var running = leases.TryAcquire("a", CancellationToken.None).Lease!;
        var job = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, running.Token);
            }
            catch (OperationCanceledException)
            {
            }

            running.WasStopped.ShouldBeTrue();
            running.Dispose();
        });

        var block = await leases.BlockAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        job.IsCompleted.ShouldBeTrue();
        leases.TryAcquire("b", CancellationToken.None).Refusal.ShouldBe(SyncLeaseRefusal.Blocked);
        (await leases.AcquireAsync("b", CancellationToken.None)).ShouldBeNull();

        block.Dispose();
        using var after = leases.TryAcquire("a", CancellationToken.None).Lease;
        after.ShouldNotBeNull();
    }

    [Fact]
    public void Lease_CallerCancels_CancelsTheTokenWithoutCountingAsStopped()
    {
        using var caller = new CancellationTokenSource();
        using var lease = leases.TryAcquire("a", caller.Token).Lease!;

        caller.Cancel();

        lease.Token.IsCancellationRequested.ShouldBeTrue();
        lease.WasStopped.ShouldBeFalse();
    }
}
