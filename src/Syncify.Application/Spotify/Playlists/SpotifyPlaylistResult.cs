using System.Diagnostics.CodeAnalysis;
using Syncify.Application.Spotify.Login;

namespace Syncify.Application.Spotify.Playlists;

public sealed record SpotifyPlaylistResult<T>
    where T : class
{
    private SpotifyPlaylistResult(T? value, SpotifyPlaylistError? error, TimeSpan? retryAfter)
    {
        Value = value;
        Error = error;
        RetryAfter = retryAfter;
    }

    public T? Value { get; }

    public SpotifyPlaylistError? Error { get; }

    /// <summary>Set when <see cref="Error"/> is <see cref="SpotifyPlaylistError.RateLimited"/>: how long Spotify asked to wait.</summary>
    public TimeSpan? RetryAfter { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Value is not null;

    public static SpotifyPlaylistResult<T> Success(T value) => new(value, null, null);

    public static SpotifyPlaylistResult<T> Failure(SpotifyPlaylistError error) => error == SpotifyPlaylistError.RateLimited
        ? throw new ArgumentException("Use RateLimited, which carries the wait.", nameof(error))
        : new(null, error, null);

    public static SpotifyPlaylistResult<T> RateLimited(TimeSpan retryAfter) => new(null, SpotifyPlaylistError.RateLimited, retryAfter);

    /// <summary>The same failure as a result of another type, to pass it on.</summary>
    public SpotifyPlaylistResult<TOther> AsFailure<TOther>()
        where TOther : class =>
        IsSuccess
            ? throw new InvalidOperationException("Only a failure can be passed on as another result type.")
            : new SpotifyPlaylistResult<TOther>(null, Error, RetryAfter);

    /// <summary>The playlist result for a token request that did not return a token.</summary>
    public static SpotifyPlaylistResult<T> From(SpotifyAccessTokenResult token) => token.Status switch
    {
        SpotifyAccessTokenStatus.NotConnected => Failure(SpotifyPlaylistError.NotConnected),
        SpotifyAccessTokenStatus.ReconnectRequired => Failure(SpotifyPlaylistError.ReconnectRequired),
        SpotifyAccessTokenStatus.RateLimited => RateLimited(token.RetryAfter!.Value),
        _ => throw new ArgumentException($"The token request succeeded: {token}.", nameof(token)),
    };
}

public enum SpotifyPlaylistError
{
    /// <summary>No Spotify account is connected.</summary>
    NotConnected,

    /// <summary>The stored login stopped working and was deleted; the owner has to log in again.</summary>
    ReconnectRequired,

    /// <summary>The playlist does not exist, or was deleted (Spotify answers 404).</summary>
    NotFound,

    /// <summary>The connected account may not change or read this playlist, e.g. it does not own it (Spotify answers 403).</summary>
    Forbidden,

    /// <summary>Spotify rate limited the request and the client gave up; see <see cref="SpotifyPlaylistResult{T}.RetryAfter"/>.</summary>
    RateLimited,
}
