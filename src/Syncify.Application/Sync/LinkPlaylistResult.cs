using Syncify.Application.YouTube;
using Syncify.Domain.Sync;

namespace Syncify.Application.Sync;

public sealed record LinkPlaylistResult
{
    private LinkPlaylistResult(LinkPlaylistStatus status, PlaylistLink? link, YouTubeError? youTubeError, TimeSpan? retryAfter)
    {
        Status = status;
        Link = link;
        YouTubeError = youTubeError;
        RetryAfter = retryAfter;
    }

    public LinkPlaylistStatus Status { get; }

    /// <summary>Set when <see cref="Status"/> is <see cref="LinkPlaylistStatus.Linked"/> or <see cref="LinkPlaylistStatus.AlreadyLinked"/>.</summary>
    public PlaylistLink? Link { get; }

    public YouTubeError? YouTubeError { get; }

    public TimeSpan? RetryAfter { get; }

    public static LinkPlaylistResult Linked(PlaylistLink link) => new(LinkPlaylistStatus.Linked, link, null, null);

    public static LinkPlaylistResult AlreadyLinked(PlaylistLink link) => new(LinkPlaylistStatus.AlreadyLinked, link, null, null);

    public static LinkPlaylistResult YouTubeFailed(YouTubeError error) => new(LinkPlaylistStatus.YouTubeFailed, null, error, null);

    public static LinkPlaylistResult RateLimited(TimeSpan retryAfter) => new(LinkPlaylistStatus.RateLimited, null, null, retryAfter);

    public static LinkPlaylistResult Failed(LinkPlaylistStatus status) => status switch
    {
        LinkPlaylistStatus.NotConnected or LinkPlaylistStatus.ReconnectRequired or LinkPlaylistStatus.SpotifyForbidden =>
            new(status, null, null, null),
        _ => throw new ArgumentException($"{status} has its own factory.", nameof(status)),
    };
}

public enum LinkPlaylistStatus
{
    /// <summary>A Spotify playlist was created and the link stored.</summary>
    Linked,

    /// <summary>The YouTube playlist was linked before; that link is returned and nothing was created.</summary>
    AlreadyLinked,

    YouTubeFailed,
    NotConnected,
    ReconnectRequired,

    /// <summary>Spotify refused to create the playlist (403), e.g. the account is not allowed to use the app.</summary>
    SpotifyForbidden,

    RateLimited,
}
