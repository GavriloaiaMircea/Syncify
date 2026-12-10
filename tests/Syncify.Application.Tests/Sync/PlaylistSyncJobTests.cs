using System.Net;
using Microsoft.Extensions.Logging;
using Syncify.Application.Sync;
using Syncify.Application.Tests.Fakes;
using Syncify.Domain.Sync;
using static Syncify.Application.Tests.Sync.SyncTestBed;

namespace Syncify.Application.Tests.Sync;

public sealed class PlaylistSyncJobTests
{
    [Fact]
    public async Task RunAsync_RateLimited_StoresWhenTheLinkMayRunAgain()
    {
        using var bed = new SyncTestBed(Song(1)).Matches(1);
        bed.Search.RateLimits(StrictQuery(1), TimeSpan.FromHours(24));
        var link = await bed.LinkAsync();
        bed.Time.Advance(TimeSpan.FromMinutes(5));

        await bed.SyncJob().RunAsync(link.Id, CancellationToken.None);

        bed.Store.LastRuns[link.Id].Outcome.ShouldBe(SyncRunOutcome.RateLimited);
        bed.Store.RetryNotBefore[link.Id].ShouldBe(Now.AddMinutes(5).AddHours(24));
    }

    [Fact]
    public async Task RunAsync_CompletedAfterARateLimit_ClearsTheWait()
    {
        using var bed = new SyncTestBed(Song(1)).Matches(1);
        var link = await bed.LinkAsync();
        await bed.Store.SaveRetryNotBeforeAsync(link.Id, Now.AddHours(-1), CancellationToken.None);

        await bed.SyncJob().RunAsync(link.Id, CancellationToken.None);

        bed.Store.LastRuns[link.Id].Outcome.ShouldBe(SyncRunOutcome.Completed);
        bed.Store.RetryNotBefore[link.Id].ShouldBeNull();
    }

    [Fact]
    public async Task RunAsync_UnexpectedException_RecordsAFailedRunAndDoesNotThrow()
    {
        using var bed = new SyncTestBed(Song(1)).Matches(1);
        var link = await bed.LinkAsync();
        bed.YouTube.Throws = new HttpRequestException("Connection reset.");
        bed.Time.Advance(TimeSpan.FromMinutes(1));

        await bed.SyncJob().RunAsync(link.Id, CancellationToken.None);

        bed.Store.LastRuns[link.Id].ShouldBe(new SyncRunSummary(Now.AddMinutes(1), Now.AddMinutes(1), SyncRunOutcome.Failed, null));
    }

    [Fact]
    public async Task RunAsync_UnexpectedException_LogsTheTypeAndStatusButNotTheMessage()
    {
        using var bed = new SyncTestBed(Song(1)).Matches(1);
        var link = await bed.LinkAsync();
        const string spotifyText = "Spotify error text quoting fakePlaylistId00000001";
        bed.YouTube.Throws = new HttpRequestException(spotifyText, null, HttpStatusCode.BadGateway);
        var logger = new ListLogger<PlaylistSyncJob>();

        await new PlaylistSyncJob(bed.SyncService(), bed.Store, bed.Time, logger).RunAsync(link.Id, CancellationToken.None);

        var (level, text) = logger.Entries.ShouldHaveSingleItem();
        level.ShouldBe(LogLevel.Error);
        text.ShouldContain(nameof(HttpRequestException));
        text.ShouldContain("502");
        text.ShouldContain(link.Id.ToString());
        text.ShouldNotContain(spotifyText);
    }

    [Fact]
    public async Task RunAsync_Cancelled_ThrowsAndRecordsNothing()
    {
        using var bed = new SyncTestBed(Song(1)).Matches(1);
        var link = await bed.LinkAsync();
        var (reached, _) = bed.YouTube.HoldReads();
        using var stopping = new CancellationTokenSource();

        var job = bed.SyncJob().RunAsync(link.Id, stopping.Token);
        await reached.WaitAsync(TimeSpan.FromSeconds(10));
        await stopping.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => job);
        bed.Store.LastRuns.ShouldNotContainKey(link.Id);
    }

    [Fact]
    public async Task RunAsync_LinkUnknown_RecordsNothing()
    {
        using var bed = new SyncTestBed(Song(1));

        await bed.SyncJob().RunAsync(Guid.NewGuid(), CancellationToken.None);

        bed.Store.LastRuns.ShouldBeEmpty();
        bed.Store.RetryNotBefore.ShouldBeEmpty();
    }
}
