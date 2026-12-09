using System.Diagnostics.CodeAnalysis;

namespace Syncify.Application.Spotify.Login;

public sealed record SpotifyAccessTokenResult
{
    private SpotifyAccessTokenResult(SpotifyAccessTokenStatus status, string? accessToken, TimeSpan? retryAfter)
    {
        Status = status;
        AccessToken = accessToken;
        RetryAfter = retryAfter;
    }

    public SpotifyAccessTokenStatus Status { get; }

    public string? AccessToken { get; }

    /// <summary>How long Spotify asked to wait when the token request was rate limited.</summary>
    public TimeSpan? RetryAfter { get; }

    [MemberNotNullWhen(true, nameof(AccessToken))]
    public bool IsSuccess => Status == SpotifyAccessTokenStatus.Success;

    public static SpotifyAccessTokenResult NotConnected { get; } = new(SpotifyAccessTokenStatus.NotConnected, null, null);

    public static SpotifyAccessTokenResult ReconnectRequired { get; } = new(SpotifyAccessTokenStatus.ReconnectRequired, null, null);

    public static SpotifyAccessTokenResult Success(string accessToken) => new(SpotifyAccessTokenStatus.Success, accessToken, null);

    public static SpotifyAccessTokenResult RateLimited(TimeSpan retryAfter) => new(SpotifyAccessTokenStatus.RateLimited, null, retryAfter);

    // Keeps the token out of logs and exception messages that format the record.
    public override string ToString() => $"{nameof(SpotifyAccessTokenResult)} {{ Status = {Status}, RetryAfter = {RetryAfter} }}";
}

public enum SpotifyAccessTokenStatus
{
    Success,

    /// <summary>No Spotify account is connected.</summary>
    NotConnected,

    /// <summary>
    /// The stored login no longer works: Spotify refused the refresh token (expired or revoked) or it could not be
    /// decrypted. The connection has been deleted; the owner has to log in again.
    /// </summary>
    ReconnectRequired,

    /// <summary>Spotify rate limited the token request. The stored login is kept.</summary>
    RateLimited,
}
