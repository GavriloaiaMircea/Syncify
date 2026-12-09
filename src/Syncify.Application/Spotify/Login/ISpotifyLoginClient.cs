namespace Syncify.Application.Spotify.Login;

/// <summary>The Spotify side of the Authorization Code flow with PKCE.</summary>
public interface ISpotifyLoginClient
{
    /// <summary>The Spotify page where the user approves the app, which then redirects to the app's callback.</summary>
    Uri BuildAuthorizeUri(string state, string codeChallenge, IReadOnlyList<string> scopes);

    /// <summary>Exchanges the code from the callback for the user's tokens.</summary>
    Task<SpotifyCodeExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a new access token from the refresh token. Spotify may also return a new refresh token, which replaces the
    /// stored one.
    /// </summary>
    Task<SpotifyTokenRefreshResult> RefreshAccessTokenAsync(string refreshToken, CancellationToken cancellationToken);

    /// <summary>Reads <c>GET /me</c> with the user's access token.</summary>
    Task<SpotifyUserProfileResult> GetCurrentUserAsync(string accessToken, CancellationToken cancellationToken);
}
