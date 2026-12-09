using Syncify.Application.Spotify.Login;

namespace Syncify.Application.Tests.Fakes;

/// <summary>Records what the login use case asks Spotify and answers with the results set up for it.</summary>
internal sealed class FakeSpotifyLoginClient : ISpotifyLoginClient
{
    public const string AccessToken = "fake-access-token";
    public const string RefreshToken = "fake-refresh-token";

    public SpotifyCodeExchangeResult ExchangeResult { get; set; } = SpotifyCodeExchangeResult.Success(new SpotifyUserTokens(
        AccessToken,
        new DateTimeOffset(2026, 12, 9, 13, 0, 0, TimeSpan.Zero),
        RefreshToken,
        ["playlist-modify-private", "playlist-read-private"]));

    public SpotifyUserProfileResult ProfileResult { get; set; } =
        SpotifyUserProfileResult.Success(new SpotifyUserProfile("fake-account-id", "Fake Owner"));

    public (string State, string CodeChallenge, IReadOnlyList<string> Scopes)? AuthorizeRequest { get; private set; }

    public List<(string Code, string CodeVerifier)> Exchanges { get; } = [];

    public List<string> ProfileRequests { get; } = [];

    public Uri BuildAuthorizeUri(string state, string codeChallenge, IReadOnlyList<string> scopes)
    {
        AuthorizeRequest = (state, codeChallenge, scopes);
        return new Uri($"https://accounts.example/authorize?state={state}");
    }

    public Task<SpotifyCodeExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken)
    {
        Exchanges.Add((code, codeVerifier));
        return Task.FromResult(ExchangeResult);
    }

    public Task<SpotifyUserProfileResult> GetCurrentUserAsync(string accessToken, CancellationToken cancellationToken)
    {
        ProfileRequests.Add(accessToken);
        return Task.FromResult(ProfileResult);
    }
}
