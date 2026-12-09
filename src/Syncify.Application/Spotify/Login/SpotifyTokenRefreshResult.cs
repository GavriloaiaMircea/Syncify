using System.Diagnostics.CodeAnalysis;

namespace Syncify.Application.Spotify.Login;

public sealed record SpotifyTokenRefreshResult
{
    private SpotifyTokenRefreshResult(SpotifyRefreshedTokens? tokens, bool refreshTokenRejected, TimeSpan? retryAfter)
    {
        Tokens = tokens;
        RefreshTokenRejected = refreshTokenRejected;
        RetryAfter = retryAfter;
    }

    public SpotifyRefreshedTokens? Tokens { get; }

    /// <summary>
    /// Spotify answered <c>invalid_grant</c>: the refresh token expired (180 days after login) or the user revoked
    /// the app. Only a new login helps.
    /// </summary>
    public bool RefreshTokenRejected { get; }

    /// <summary>How long Spotify asked to wait when the token request was rate limited.</summary>
    public TimeSpan? RetryAfter { get; }

    [MemberNotNullWhen(true, nameof(Tokens))]
    public bool IsSuccess => Tokens is not null;

    public static SpotifyTokenRefreshResult Success(SpotifyRefreshedTokens tokens) => new(tokens, false, null);

    public static SpotifyTokenRefreshResult Rejected() => new(null, true, null);

    public static SpotifyTokenRefreshResult RateLimited(TimeSpan retryAfter) => new(null, false, retryAfter);
}
