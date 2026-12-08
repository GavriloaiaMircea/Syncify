using System.Diagnostics.CodeAnalysis;

namespace Syncify.Application.Spotify;

public sealed record SpotifySearchResult
{
    private SpotifySearchResult(IReadOnlyList<SpotifyTrack>? tracks, TimeSpan? retryAfter)
    {
        Tracks = tracks;
        RetryAfter = retryAfter;
    }

    public IReadOnlyList<SpotifyTrack>? Tracks { get; }

    /// <summary>
    /// How long Spotify asked to wait when the request was rate limited and the client gave up: the wait was longer
    /// than it would sit out, the retries ran out, or the app's quota was used up (never retried).
    /// </summary>
    public TimeSpan? RetryAfter { get; }

    [MemberNotNullWhen(true, nameof(Tracks))]
    [MemberNotNullWhen(false, nameof(RetryAfter))]
    public bool IsSuccess => Tracks is not null;

    public static SpotifySearchResult Success(IReadOnlyList<SpotifyTrack> tracks) => new(tracks, null);

    public static SpotifySearchResult RateLimited(TimeSpan retryAfter) => new(null, retryAfter);
}
