using System.Diagnostics.CodeAnalysis;

namespace Syncify.Application.Spotify.Login;

public sealed record SpotifyUserProfileResult
{
    private SpotifyUserProfileResult(SpotifyUserProfile? profile, TimeSpan? retryAfter)
    {
        Profile = profile;
        RetryAfter = retryAfter;
    }

    public SpotifyUserProfile? Profile { get; }

    /// <summary>How long Spotify asked to wait when the request was rate limited and the client gave up.</summary>
    public TimeSpan? RetryAfter { get; }

    [MemberNotNullWhen(true, nameof(Profile))]
    [MemberNotNullWhen(false, nameof(RetryAfter))]
    public bool IsSuccess => Profile is not null;

    public static SpotifyUserProfileResult Success(SpotifyUserProfile profile) => new(profile, null);

    public static SpotifyUserProfileResult RateLimited(TimeSpan retryAfter) => new(null, retryAfter);
}
