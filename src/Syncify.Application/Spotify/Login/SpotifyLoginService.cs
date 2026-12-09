using Syncify.Domain.Spotify;

namespace Syncify.Application.Spotify.Login;

/// <summary>Connects the owner's Spotify account with the Authorization Code flow and PKCE.</summary>
public sealed class SpotifyLoginService(
    ISpotifyLoginClient spotify,
    PendingSpotifyLogins pendingLogins,
    ISpotifyConnectionStore connections,
    ISpotifyUserAccessToken accessToken,
    TimeProvider timeProvider)
{
    // The value Spotify (like RFC 6749) sends when the user clicks Cancel on the consent page.
    private const string AccessDenied = "access_denied";

    /// <summary>Starts a login and returns the Spotify page to send the user to.</summary>
    public Uri StartLogin()
    {
        var state = SpotifyPkce.CreateState();
        var codeVerifier = SpotifyPkce.CreateCodeVerifier();
        pendingLogins.Add(state, codeVerifier);

        return spotify.BuildAuthorizeUri(state, SpotifyPkce.ChallengeFor(codeVerifier), SpotifyScopes.Requested);
    }

    /// <summary>Finishes a login from the query of Spotify's redirect to the callback.</summary>
    public async Task<SpotifyLoginOutcome> CompleteLoginAsync(
        string? code,
        string? state,
        string? error,
        CancellationToken cancellationToken)
    {
        // Checked first, even for a denial: a callback this app did not start must not change anything.
        if (!pendingLogins.TryTake(state, out var codeVerifier))
        {
            return SpotifyLoginOutcome.InvalidState;
        }

        if (!string.IsNullOrEmpty(error))
        {
            return error == AccessDenied ? SpotifyLoginOutcome.Denied : SpotifyLoginOutcome.AuthorizationFailed;
        }

        if (string.IsNullOrEmpty(code))
        {
            return SpotifyLoginOutcome.AuthorizationFailed;
        }

        var exchange = await spotify.ExchangeCodeAsync(code, codeVerifier, cancellationToken);
        if (!exchange.IsSuccess)
        {
            return SpotifyLoginOutcome.CodeRejected;
        }

        var tokens = exchange.Tokens;
        var profile = await spotify.GetCurrentUserAsync(tokens.AccessToken, cancellationToken);
        if (!profile.IsSuccess)
        {
            return SpotifyLoginOutcome.RateLimited;
        }

        var connection = SpotifyConnection.Authorize(
            profile.Profile.AccountId,
            profile.Profile.DisplayName,
            tokens.RefreshToken,
            tokens.GrantedScopes,
            timeProvider);
        await connections.SaveAsync(connection, cancellationToken);
        accessToken.Set(tokens.AccessToken, tokens.AccessTokenExpiresAt);

        return SpotifyLoginOutcome.Connected;
    }
}
