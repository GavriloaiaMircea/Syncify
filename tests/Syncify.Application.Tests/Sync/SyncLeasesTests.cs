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

        // Only the release below can complete it, so this holds without waiting for anything.
        waiting.IsCompleted.ShouldBeFalse();

        first.Dispose();
        using var second = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        second.ShouldNotBeNull();
    }

    [Fact]
    public async Task BlockAsync_LeasesHeld_StopsThemWaitsForThemAndRefusesNewOnesUntilDisposed()
    {
        var running = leases.TryAcquire("a", CancellationToken.None).Lease!;

        var blocking = leases.BlockAsync(CancellationToken.None);

        running.Token.IsCancellationRequested.ShouldBeTrue();
        running.WasStopped.ShouldBeTrue();

        // Only the job letting go of its lease can complete the block, so this holds without waiting for anything.
        blocking.IsCompleted.ShouldBeFalse();
        running.Dispose();
        var block = await blocking.WaitAsync(TimeSpan.FromSeconds(5));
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

    [Fact]
    public async Task TakeOverAsync_KeyHeld_StopsTheHolderAndTakesTheLeaseOnceItLetsGo()
    {
        var running = leases.TryAcquire("a", CancellationToken.None).Lease!;
        using var other = leases.TryAcquire("b", CancellationToken.None).Lease!;

        var takingOver = leases.TakeOverAsync("a", CancellationToken.None);

        running.WasStopped.ShouldBeTrue();
        other.WasStopped.ShouldBeFalse();

        // Only the holder letting go can complete it, so this holds without waiting for anything.
        takingOver.IsCompleted.ShouldBeFalse();
        running.Dispose();
        using var taken = await takingOver.WaitAsync(TimeSpan.FromSeconds(5));
        taken.ShouldNotBeNull();
        leases.TryAcquire("a", CancellationToken.None).Refusal.ShouldBe(SyncLeaseRefusal.AlreadyHeld);
    }

    [Fact]
    public async Task TakeOverAsync_KeyFree_TakesTheLeaseAtOnce()
    {
        using var taken = await leases.TakeOverAsync("a", CancellationToken.None);

        taken.ShouldNotBeNull();
    }

    [Fact]
    public async Task TakeOverAsync_DisconnectUnderWay_ReturnsNull()
    {
        using var block = await leases.BlockAsync(CancellationToken.None);

        (await leases.TakeOverAsync("a", CancellationToken.None)).ShouldBeNull();
    }
}
