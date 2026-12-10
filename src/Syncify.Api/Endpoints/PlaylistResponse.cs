using Syncify.Application.Sync;
using Syncify.Domain.Sync;

namespace Syncify.Api.Endpoints;

/// <summary>
/// A linked playlist. Of the Spotify side only the playlist's URL, so the dashboard can link back to Spotify: no track
/// names or other Spotify metadata.
/// </summary>
/// <param name="State">Whether a sync of the link is queued or running now.</param>
/// <param name="RetryNotBefore">Set after Spotify rate limited a run: "Sync now" is refused until then.</param>
/// <param name="LastRun">The last finished run, or null when the link was never synced.</param>
internal sealed record PlaylistResponse(
    Guid Id,
    string YouTubePlaylistId,
    Uri YouTubePlaylistUrl,
    Uri SpotifyPlaylistUrl,
    DateTimeOffset CreatedAt,
    SyncJobState State,
    DateTimeOffset? RetryNotBefore,
    SyncRunSummary? LastRun)
{
    public static PlaylistResponse From(PlaylistLinkView view)
    {
        var link = view.Link;
        return new PlaylistResponse(
            link.Id,
            link.YouTubePlaylistId.Value,
            link.YouTubePlaylistId.Url,
            link.SpotifyPlaylistUrl,
            link.CreatedAt,
            view.State,
            link.RetryNotBefore,
            link.LastRun);
    }
}
