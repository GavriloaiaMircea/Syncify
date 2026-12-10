using Syncify.Application.Sync;
using static Syncify.Application.Tests.Sync.SyncTestBed;

namespace Syncify.Application.Tests.Sync;

public sealed class SyncNowServiceTests
{
    [Fact]
    public async Task RequestAsync_LinkIdle_QueuesIt()
    {
        using var bed = new SyncTestBed(Song(1));
        var link = await bed.LinkAsync();

        var result = await bed.SyncNowService().RequestAsync(link.Id, CancellationToken.None);

        result.ShouldBe(SyncNowResult.Queued);
        bed.Queue.GetState(link.Id).ShouldBe(SyncJobState.Queued);
    }

    [Fact]
    public async Task RequestAsync_UnknownLink_ReturnsLinkNotFound()
    {
        using var bed = new SyncTestBed(Song(1));

        var result = await bed.SyncNowService().RequestAsync(Guid.NewGuid(), CancellationToken.None);

        result.ShouldBe(SyncNowResult.LinkNotFound);
    }

    [Fact]
    public async Task RequestAsync_NotConnected_ReturnsNotConnectedWithoutQueueing()
    {
        using var bed = new SyncTestBed(Song(1));
        var link = await bed.LinkAsync();
        bed.Connections.Connection = null;

        var result = await bed.SyncNowService().RequestAsync(link.Id, CancellationToken.None);

        result.ShouldBe(SyncNowResult.NotConnected);
        bed.Queue.GetState(link.Id).ShouldBe(SyncJobState.Idle);
    }

    [Fact]
    public async Task RequestAsync_AlreadyQueuedOrRunning_IsRefused()
    {
        using var bed = new SyncTestBed(Song(1));
        var link = await bed.LinkAsync();
        var service = bed.SyncNowService();
        await service.RequestAsync(link.Id, CancellationToken.None);

        var whileQueued = await service.RequestAsync(link.Id, CancellationToken.None);
        await bed.Queue.StartNextAsync(CancellationToken.None);
        var whileRunning = await service.RequestAsync(link.Id, CancellationToken.None);

        whileQueued.ShouldBe(SyncNowResult.AlreadyQueued);
        whileRunning.ShouldBe(SyncNowResult.AlreadyRunning);
    }

    [Fact]
    public async Task RequestAsync_AfterARateLimitedRun_IsRefusedUntilTheStoredTime()
    {
        using var bed = new SyncTestBed(Song(1)).Matches(1);
        bed.Search.RateLimits(StrictQuery(1), TimeSpan.FromHours(2));
        var link = await bed.LinkAsync();
        await bed.SyncJob().RunAsync(link.Id, CancellationToken.None);

        var early = await bed.SyncNowService().RequestAsync(link.Id, CancellationToken.None);
        bed.Time.Advance(TimeSpan.FromHours(2));
        var onTime = await bed.SyncNowService().RequestAsync(link.Id, CancellationToken.None);

        early.ShouldBe(SyncNowResult.RetryLater(Now.AddHours(2)));
        bed.Queue.GetState(link.Id).ShouldBe(SyncJobState.Queued);
        onTime.ShouldBe(SyncNowResult.Queued);
    }
}
