namespace Syncify.Application.Spotify.Login;

/// <summary>
/// The connected user's current access token, kept in memory only. It lasts about an hour; after a restart it is
/// gone and a new one is obtained from the stored refresh token.
/// </summary>
public interface ISpotifyUserAccessToken
{
    void Set(string accessToken, DateTimeOffset expiresAt);

    void Clear();
}
