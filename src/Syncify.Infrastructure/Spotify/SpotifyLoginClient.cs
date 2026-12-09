using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Syncify.Application.Spotify.Login;

namespace Syncify.Infrastructure.Spotify;

/// <summary>
/// Authorization Code with PKCE: no client secret is sent, the code verifier proves the exchange comes from the app
/// that started the login. Never logs codes or tokens.
/// </summary>
internal sealed partial class SpotifyLoginClient(
    IHttpClientFactory httpClientFactory,
    IOptions<SpotifyOptions> options,
    TimeProvider timeProvider,
    ILogger<SpotifyLoginClient> logger) : ISpotifyLoginClient
{
    /// <summary>Web API requests made with the user's token. They go through <see cref="SpotifyRateLimitHandler"/>.</summary>
    public const string UserApiHttpClientName = "SpotifyUserApi";

    /// <summary>The accounts service for the code exchange and token refresh. It never retries a POST.</summary>
    public const string UserAccountsHttpClientName = "SpotifyUserAccounts";

    // Wrong client ID or redirect URI: configuration to fix, not a login outcome.
    private const string InvalidClient = "invalid_client";

    // A refresh token that expired or was revoked: the user has to log in again.
    private const string InvalidGrant = "invalid_grant";

    public Uri BuildAuthorizeUri(string state, string codeChallenge, IReadOnlyList<string> scopes)
    {
        var settings = options.Value;
        var query = string.Join('&', new (string Name, string Value)[]
        {
            ("response_type", "code"),
            ("client_id", settings.ClientId),
            ("redirect_uri", settings.RedirectUri.ToString()),
            ("state", state),
            ("code_challenge_method", "S256"),
            ("code_challenge", codeChallenge),
            ("scope", string.Join(' ', scopes)),
        }.Select(parameter => $"{parameter.Name}={Uri.EscapeDataString(parameter.Value)}"));

        return new Uri(settings.AccountsBaseAddress, $"authorize?{query}");
    }

    public async Task<SpotifyCodeExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var http = httpClientFactory.CreateClient(UserAccountsHttpClientName);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/token")
        {
            Content = new FormUrlEncodedContent(
            [
                new("grant_type", "authorization_code"),
                new("code", code),
                new("redirect_uri", settings.RedirectUri.ToString()),
                new("client_id", settings.ClientId),
                new("code_verifier", codeVerifier),
            ]),
        };

        var requestedAt = timeProvider.GetUtcNow();
        using var response = await http.SendAsync(request, cancellationToken);

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var error = await ReadTokenErrorAsync(response, cancellationToken) ?? "unknown";
            if (error == InvalidClient)
            {
                throw new HttpRequestException(
                    $"Spotify rejected the code exchange with {InvalidClient}. Check Spotify:ClientId and Spotify:RedirectUri.",
                    inner: null,
                    response.StatusCode);
            }

            LogCodeRejected(logger, error);
            return SpotifyCodeExchangeResult.Rejected(error);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Spotify code exchange failed with {(int)response.StatusCode}.", inner: null, response.StatusCode);
        }

        var body = await response.Content.ReadFromJsonAsync<UserTokenResponse>(cancellationToken)
            ?? throw new InvalidOperationException("Spotify returned an empty token response.");
        if (string.IsNullOrWhiteSpace(body.AccessToken) || string.IsNullOrWhiteSpace(body.RefreshToken))
        {
            throw new InvalidOperationException("Spotify's code exchange response has no access token or no refresh token.");
        }

        return SpotifyCodeExchangeResult.Success(new SpotifyUserTokens(
            body.AccessToken,
            requestedAt + TimeSpan.FromSeconds(body.ExpiresIn),
            body.RefreshToken,
            (body.Scope ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }

    public async Task<SpotifyTokenRefreshResult> RefreshAccessTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

        var http = httpClientFactory.CreateClient(UserAccountsHttpClientName);

        // PKCE: the client ID instead of the secret, as in the code exchange.
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/token")
        {
            Content = new FormUrlEncodedContent(
            [
                new("grant_type", "refresh_token"),
                new("refresh_token", refreshToken),
                new("client_id", options.Value.ClientId),
            ]),
        };

        var requestedAt = timeProvider.GetUtcNow();
        using var response = await http.SendAsync(request, cancellationToken);

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            var error = await ReadTokenErrorAsync(response, cancellationToken);
            if (error == InvalidGrant)
            {
                return SpotifyTokenRefreshResult.Rejected();
            }

            // invalid_client and anything else is configuration or a bug, not something a new login fixes.
            throw new HttpRequestException(
                $"Spotify rejected the token refresh with {error ?? "no error code"}. Check Spotify:ClientId.",
                inner: null,
                response.StatusCode);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return SpotifyTokenRefreshResult.RateLimited(SpotifyRetryAfter.Read(response, timeProvider.GetUtcNow()));
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Spotify token refresh failed with {(int)response.StatusCode}.", inner: null, response.StatusCode);
        }

        var body = await response.Content.ReadFromJsonAsync<UserTokenResponse>(cancellationToken)
            ?? throw new InvalidOperationException("Spotify returned an empty token response.");
        if (string.IsNullOrWhiteSpace(body.AccessToken))
        {
            throw new InvalidOperationException("Spotify's token refresh response has no access token.");
        }

        return SpotifyTokenRefreshResult.Success(new SpotifyRefreshedTokens(
            body.AccessToken,
            requestedAt + TimeSpan.FromSeconds(body.ExpiresIn),
            string.IsNullOrWhiteSpace(body.RefreshToken) ? null : body.RefreshToken));
    }

    public async Task<SpotifyUserProfileResult> GetCurrentUserAsync(string accessToken, CancellationToken cancellationToken)
    {
        var http = httpClientFactory.CreateClient(UserApiHttpClientName);

        var (sent, retryAfter) = await SpotifyRateLimitRetries.SendAsync(
            http,
            () => new HttpRequestMessage(HttpMethod.Get, "me")
            {
                Headers = { Authorization = new AuthenticationHeaderValue("Bearer", accessToken) },
            },
            options.Value,
            timeProvider,
            cancellationToken);
        if (sent is null)
        {
            return SpotifyUserProfileResult.RateLimited(retryAfter);
        }

        using var response = sent;
        if (!response.IsSuccessStatusCode)
        {
            var message = (await SpotifyErrorBody.ReadAsync(response, cancellationToken))?.Message;
            throw new HttpRequestException(
                $"Spotify GET /me failed with {(int)response.StatusCode} ({message ?? "no message"}).",
                inner: null,
                response.StatusCode);
        }

        var profile = await response.Content.ReadFromJsonAsync<UserProfileResponse>(cancellationToken)
            ?? throw new InvalidOperationException("Spotify GET /me returned an empty body.");

        // Spotify asks apps to link accounts by account_id, not the older id; without it the account cannot be identified.
        if (string.IsNullOrWhiteSpace(profile.AccountId))
        {
            throw new InvalidOperationException("Spotify GET /me returned no account_id.");
        }

        return SpotifyUserProfileResult.Success(new SpotifyUserProfile(profile.AccountId, profile.DisplayName));
    }

    private static async Task<string?> ReadTokenErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return (await response.Content.ReadFromJsonAsync<TokenErrorResponse>(cancellationToken))?.Error;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Spotify refused the login code exchange: {Error}")]
    private static partial void LogCodeRejected(ILogger logger, string error);
}
