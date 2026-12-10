using Syncify.Application.Sync;
using Syncify.Domain.Sync;
using static Syncify.Application.Tests.Sync.SyncTestBed;

namespace Syncify.Application.Tests.Sync;

/// <summary>The unlink flow against the fake store; the store's delete rules are tested on Postgres in Infrastructure.</summary>
public sealed class PlaylistUnlinkServiceTests
{
    [Fact]
    public async Task UnlinkAsync_SyncedLink_DeletesItAndItsSpotifyTrackIds()
    {
        using var bed = new SyncTestBed(Song(1), Song(2)).Matches(1);
        var link = await bed.LinkAsync();
        await bed.SyncAsync(link.Id);
        bed.Store.Matches.Count.ShouldBe(2);

        var unlinked = await bed.UnlinkService().UnlinkAsync(link.Id, CancellationToken.None);

        unlinked.ShouldBeTrue();
        bed.Store.Links.ShouldBeEmpty();
        bed.Store.SyncedVideos.ShouldBeEmpty();
        bed.Store.Matches.Values.ShouldAllBe(match => match.SpotifyTrackId == null);
        bed.Store.Matches.Values.ShouldHaveSingleItem().Status.ShouldBe(VideoMatchStatus.NotFound);

        // The Spotify playlist is the owner's: unlinking leaves it and its tracks alone.
        bed.SpotifyPlaylist(link).ShouldBe([Uri(1)]);
    }

    [Fact]
    public async Task UnlinkAsync_UnknownLink_ReturnsFalse()
    {
        using var bed = new SyncTestBed(Song(1));

        (await bed.UnlinkService().UnlinkAsync(Guid.NewGuid(), CancellationToken.None)).ShouldBeFalse();
    }

    [Fact]
    public async Task UnlinkAsync_SyncQueued_DropsIt()
    {
        using var bed = new SyncTestBed(Song(1));
        var link = await bed.LinkAsync();
        bed.Queue.TryEnqueue(link.Id);

        await bed.UnlinkService().UnlinkAsync(link.Id, CancellationToken.None);

        bed.Queue.GetState(link.Id).ShouldBe(SyncJobState.Idle);
    }

    [Fact]
    public async Task UnlinkAsync_SyncRunning_StopsItBeforeDeletingAndNothingIsRecordedAfterwards()
    {
        using var bed = new SyncTestBed(Song(1)).Matches(1);
        var link = await bed.LinkAsync();
        var (reached, _) = bed.YouTube.HoldReads();
        var sync = bed.SyncAsync(link.Id);
        await reached.WaitAsync(TimeSpan.FromSeconds(10));

        var unlinked = await bed.UnlinkService().UnlinkAsync(link.Id, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

        unlinked.ShouldBeTrue();
        (await sync.WaitAsync(TimeSpan.FromSeconds(10))).ShouldBe(PlaylistSyncResult.Disconnected);
        bed.Store.Links.ShouldBeEmpty();
        bed.Store.LastRuns.ShouldBeEmpty();
        bed.Store.Matches.ShouldBeEmpty();
    }
}
