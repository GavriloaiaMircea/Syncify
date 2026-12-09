using Syncify.Application.Spotify.Playlists;
using Syncify.Application.YouTube;
using Syncify.Domain.Playlists;
using Syncify.Domain.Sync;

namespace Syncify.Application.Sync;

/// <summary>Links a YouTube playlist to a new private Spotify playlist. Linking does not sync.</summary>
public sealed class PlaylistLinkService(
    IYouTubeClient youTube,
    ISpotifyPlaylistClient spotifyPlaylists,
    IPlaylistSyncStore store,
    SyncLeases leases,
    TimeProvider timeProvider)
{
    public const string SpotifyPlaylistDescription = "Synced from YouTube by Syncify";

    public async Task<LinkPlaylistResult> LinkAsync(YouTubePlaylistId youTubePlaylistId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(youTubePlaylistId);

        // Waits for another request linking the same playlist, so both get the one link instead of two Spotify playlists.
        using var lease = await leases.AcquireAsync(SyncLeases.LinkKey(youTubePlaylistId.Value), cancellationToken);
        if (lease is null)
        {
            return LinkPlaylistResult.Failed(LinkPlaylistStatus.NotConnected);
        }

        if (await store.FindLinkAsync(youTubePlaylistId, lease.Token) is { } existing)
        {
            return LinkPlaylistResult.AlreadyLinked(existing);
        }

        var playlist = await youTube.GetPlaylistAsync(youTubePlaylistId, lease.Token);
        if (!playlist.IsSuccess)
        {
            return LinkPlaylistResult.YouTubeFailed(playlist.Error.Value);
        }

        var name = string.IsNullOrWhiteSpace(playlist.Playlist.Title)
            ? $"YouTube playlist {youTubePlaylistId.Value}"
            : playlist.Playlist.Title;

        // From here on the request token is not used: once Spotify has created the playlist the link must be stored,
        // or linking again would create a second one.
        var created = await spotifyPlaylists.CreatePlaylistAsync(name, SpotifyPlaylistDescription, CancellationToken.None);
        if (!created.IsSuccess)
        {
            return created.Error switch
            {
                SpotifyPlaylistError.NotConnected => LinkPlaylistResult.Failed(LinkPlaylistStatus.NotConnected),
                SpotifyPlaylistError.ReconnectRequired => LinkPlaylistResult.Failed(LinkPlaylistStatus.ReconnectRequired),
                SpotifyPlaylistError.Forbidden => LinkPlaylistResult.Failed(LinkPlaylistStatus.SpotifyForbidden),
                SpotifyPlaylistError.RateLimited => LinkPlaylistResult.RateLimited(created.RetryAfter!.Value),
                _ => throw new InvalidOperationException($"Spotify answered {created.Error} to creating a playlist."),
            };
        }

        var link = PlaylistLink.Create(youTubePlaylistId, created.Value.Id, timeProvider);
        await store.AddLinkAsync(link, CancellationToken.None);
        return LinkPlaylistResult.Linked(link);
    }
}
