using Syncify.Application.Spotify.Login;

namespace Syncify.Application.Tests.Fakes;

internal sealed class FakeSpotifyUserAccessToken : ISpotifyUserAccessToken
{
    public (string Value, DateTimeOffset ExpiresAt)? Current { get; private set; }

    public void Set(string accessToken, DateTimeOffset expiresAt) => Current = (accessToken, expiresAt);

    public void Clear() => Current = null;
}
