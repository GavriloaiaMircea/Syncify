using Syncify.Application.Spotify.Playlists;
using Syncify.Application.Sync;
using Syncify.Application.Tests.Fakes;
using Syncify.Application.YouTube;
using static Syncify.Application.Tests.Sync.SyncTestBed;

namespace Syncify.Application.Tests.Sync;

public sealed class PlaylistLinkServiceTests : IDisposable
{
    private readonly SyncTestBed bed = new(Song(0), Song(1));

    public void Dispose() => bed.Dispose();

    [Fact]
    public async Task LinkAsync_NewPlaylist_CreatesAPrivateSpotifyPlaylistNamedLikeTheYouTubeOneAndDoesNotSync()
    {
        var result = await Link();

        result.Status.ShouldBe(LinkPlaylistStatus.Linked);
        var link = result.Link.ShouldNotBeNull();
        bed.Playlists.Created.ShouldBe([("Test playlist", "Synced from YouTube by Syncify")]);
        link.YouTubePlaylistId.ShouldBe(FakeYouTubeClient.PlaylistId);
        link.SpotifyPlaylistId.ShouldBe("spotifyPlaylist1");
        link.SpotifyPlaylistUrl.ShouldBe(new Uri("https://open.spotify.com/playlist/spotifyPlaylist1"));
        link.CreatedAt.ShouldBe(Now);
        link.LastRun.ShouldBeNull();
        bed.Store.Links.Keys.ShouldBe([link.Id]);
        bed.Search.Queries.ShouldBeEmpty();
        bed.Playlists.AddRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task LinkAsync_SamePlaylistTwice_ReturnsTheFirstLinkAndCreatesOneSpotifyPlaylist()
    {
        var first = await Link();

        var second = await Link();

        second.Status.ShouldBe(LinkPlaylistStatus.AlreadyLinked);
        second.Link!.Id.ShouldBe(first.Link!.Id);
        second.Link.SpotifyPlaylistId.ShouldBe(first.Link.SpotifyPlaylistId);
        bed.Playlists.Creates.ShouldBe(1);
        bed.YouTube.Reads.ShouldBe(1);
    }

    [Fact]
    public async Task LinkAsync_SamePlaylistTwiceAtOnce_CreatesOneSpotifyPlaylist()
    {
        bed.Playlists.CreateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Link();
        var second = Link();

        bed.Playlists.CreateGate.SetResult();
        var results = await Task.WhenAll(first, second);

        results.Select(result => result.Status).ShouldBe([LinkPlaylistStatus.Linked, LinkPlaylistStatus.AlreadyLinked], ignoreOrder: true);
        results[0].Link!.Id.ShouldBe(results[1].Link!.Id);
        bed.Playlists.Creates.ShouldBe(1);
    }

    [Theory]
    [InlineData(YouTubeError.NotFound)]
    [InlineData(YouTubeError.NotAccessible)]
    [InlineData(YouTubeError.Unsupported)]
    public async Task LinkAsync_YouTubePlaylistCannotBeRead_ReturnsTheErrorAndCreatesNothing(YouTubeError error)
    {
        bed.YouTube.Result = YouTubePlaylistResult.Failure(error);

        var result = await Link();

        result.Status.ShouldBe(LinkPlaylistStatus.YouTubeFailed);
        result.YouTubeError.ShouldBe(error);
        bed.Playlists.Creates.ShouldBe(0);
        bed.Store.Links.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(SpotifyPlaylistError.NotConnected, LinkPlaylistStatus.NotConnected)]
    [InlineData(SpotifyPlaylistError.ReconnectRequired, LinkPlaylistStatus.ReconnectRequired)]
    [InlineData(SpotifyPlaylistError.Forbidden, LinkPlaylistStatus.SpotifyForbidden)]
    public async Task LinkAsync_SpotifyRefuses_ReturnsWhyAndStoresNoLink(SpotifyPlaylistError error, LinkPlaylistStatus expected)
    {
        bed.Playlists.CreateFailure = SpotifyPlaylistResult<SpotifyCreatedPlaylist>.Failure(error);

        var result = await Link();

        result.Status.ShouldBe(expected);
        result.Link.ShouldBeNull();
        bed.Store.Links.ShouldBeEmpty();
    }

    [Fact]
    public async Task LinkAsync_SpotifyRateLimits_ReturnsTheWait()
    {
        bed.Playlists.CreateFailure = SpotifyPlaylistResult<SpotifyCreatedPlaylist>.RateLimited(TimeSpan.FromMinutes(5));

        var result = await Link();

        result.Status.ShouldBe(LinkPlaylistStatus.RateLimited);
        result.RetryAfter.ShouldBe(TimeSpan.FromMinutes(5));
        bed.Store.Links.ShouldBeEmpty();
    }

    [Fact]
    public async Task LinkAsync_UntitledYouTubePlaylist_NamesTheSpotifyPlaylistAfterItsId()
    {
        bed.YouTube.Result = YouTubePlaylistResult.Success(new YouTubePlaylist(FakeYouTubeClient.PlaylistId, " ", "Me", []));

        await Link();

        bed.Playlists.Created.ShouldHaveSingleItem().Name.ShouldBe("YouTube playlist PLOp8kZQdZGQs");
    }

    [Fact]
    public async Task LinkAsync_DuringDisconnect_ReturnsNotConnectedWithoutCreating()
    {
        using (await bed.Leases.BlockAsync(CancellationToken.None))
        {
            var result = await Link();

            result.Status.ShouldBe(LinkPlaylistStatus.NotConnected);
        }

        bed.Playlists.Creates.ShouldBe(0);
    }

    private Task<LinkPlaylistResult> Link() => bed.LinkService().LinkAsync(FakeYouTubeClient.PlaylistId, CancellationToken.None);
}
