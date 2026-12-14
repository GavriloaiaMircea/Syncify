using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Review;
using Syncify.Application.Spotify;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Sync;
using Syncify.Application.Tests.Fakes;
using Syncify.Application.YouTube;
using Syncify.Domain.Spotify;
using Syncify.Domain.Sync;

namespace Syncify.Application.Tests.Sync;

/// <summary>The sync use cases wired to fakes, with a connected Spotify account whose access token is still valid.</summary>
internal sealed class SyncTestBed : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    public SyncTestBed(params YouTubeVideo[] videos)
    {
        YouTube = FakeYouTubeClient.WithVideos(videos);
        Connections.Connection = SpotifyConnection.Authorize("account", "Owner", "refresh", ["playlist-modify-private"], Time);
        AccessToken = new SpotifyUserAccessToken(Time);
        AccessToken.Set("access", Now.AddHours(1));
    }

    public FakeTimeProvider Time { get; } = new(Now);

    public FakeYouTubeClient YouTube { get; }

    public FakeSpotifyClient Search { get; } = new();

    public FakeSpotifyPlaylistClient Playlists { get; } = new();

    public FakePlaylistSyncStore Store { get; } = new();

    public FakeSpotifyConnectionStore Connections { get; } = new();

    public SpotifyUserAccessToken AccessToken { get; }

    public SyncLeases Leases { get; } = new();

    public SyncQueue Queue { get; } = new();

    public PlaylistLinkService LinkService() => new(YouTube, Playlists, Store, Leases, Time);

    public PlaylistSyncService SyncService() => new(
        YouTube,
        new VideoTrackSearch(new SpotifyTrackFinder(Search)),
        Playlists,
        new SpotifyUserTokenService(StoredConnection(), Connections, new FakeSpotifyLoginClient(), AccessToken, NullLogger<SpotifyUserTokenService>.Instance),
        Store,
        Leases,
        Time);

    public SpotifyConnectionService ConnectionService() => new(StoredConnection(), Store, Leases, Queue, Time);

    public PlaylistSyncJob SyncJob() => new(SyncService(), Store, Time, NullLogger<PlaylistSyncJob>.Instance);

    public SyncNowService SyncNowService() => new(Store, StoredConnection(), Queue, Time);

    public PlaylistUnlinkService UnlinkService() => new(Store, Queue, Leases);

    public ReviewService ReviewService() => new(Store, Time);

    public async Task<PlaylistLink> LinkAsync()
    {
        var result = await LinkService().LinkAsync(FakeYouTubeClient.PlaylistId, CancellationToken.None);
        return result.Link.ShouldNotBeNull();
    }

    public Task<PlaylistSyncResult> SyncAsync(Guid linkId) => SyncService().SyncAsync(linkId, CancellationToken.None);

    /// <summary>The track URIs in the link's Spotify playlist.</summary>
    public IReadOnlyList<string> SpotifyPlaylist(PlaylistLink link) => Playlists.Playlists[link.SpotifyPlaylistId];

    /// <summary>Makes "Artist {n} - Song {n}" match the Spotify track with ID "t{n}".</summary>
    public SyncTestBed Matches(params int[] numbers)
    {
        foreach (var n in numbers)
        {
            Search.Returns(StrictQuery(n), FakeSpotifyClient.Track($"t{n}", $"Song {n}", $"Artist {n}"));
        }

        return this;
    }

    /// <summary>Makes "Artist {n} - Song {n}" find only a remix, "Song {n} - Remix" with ID "t{n}": the owner must review it.</summary>
    public SyncTestBed Ambiguous(params int[] numbers)
    {
        foreach (var n in numbers)
        {
            Search.Returns(StrictQuery(n), AmbiguousTrack(n));
        }

        return this;
    }

    public static SpotifyTrack AmbiguousTrack(int n) => FakeSpotifyClient.Track($"t{n}", $"Song {n} - Remix", $"Artist {n}");

    public static string StrictQuery(int n) => $"track:song {n} artist:artist {n}";

    public static YouTubeVideo Song(int n) => FakeYouTubeClient.Video(n, $"Artist {n} - Song {n}");

    public static string Uri(int n) => $"spotify:track:t{n}";

    public void Dispose() => AccessToken.Dispose();

    private SpotifyStoredConnection StoredConnection() =>
        new(Connections, AccessToken, NullLogger<SpotifyStoredConnection>.Instance);
}
