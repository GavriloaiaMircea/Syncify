using Syncify.Application.Spotify.Login;

namespace Syncify.Application.Tests.Fakes;

/// <summary>Records what the use cases ask Spotify and answers with the results set up for it.</summary>
internal sealed class FakeSpotifyLoginClient : ISpotifyLoginClient
{
    public const string AccessToken = "fake-access-token";
    public const string RefreshToken = "fake-refresh-token";
    public const string RefreshedAccessToken = "fake-refreshed-access-token";

    public static readonly DateTimeOffset RefreshedAccessTokenExpiresAt = new(2026, 12, 9, 13, 0, 0, TimeSpan.Zero);

    private int refreshCount;

    public SpotifyCodeExchangeResult ExchangeResult { get; set; } = SpotifyCodeExchangeResult.Success(new SpotifyUserTokens(
        AccessToken,
        new DateTimeOffset(2026, 12, 9, 13, 0, 0, TimeSpan.Zero),
        RefreshToken,
        ["playlist-modify-private", "playlist-read-private"]));

    public SpotifyUserProfileResult ProfileResult { get; set; } =
        SpotifyUserProfileResult.Success(new SpotifyUserProfile("fake-account-id", "Fake Owner"));

    public SpotifyTokenRefreshResult RefreshResult { get; set; } = SpotifyTokenRefreshResult.Success(
        new SpotifyRefreshedTokens(RefreshedAccessToken, RefreshedAccessTokenExpiresAt, RefreshToken: null));

    /// <summary>When set, a refresh waits for it (or for its cancellation token) before answering.</summary>
    public TaskCompletionSource? RefreshGate { get; set; }

    public (string State, string CodeChallenge, IReadOnlyList<string> Scopes)? AuthorizeRequest { get; private set; }

    public List<(string Code, string CodeVerifier)> Exchanges { get; } = [];

    public List<string> ProfileRequests { get; } = [];

    public int RefreshCount => Volatile.Read(ref refreshCount);

    public string? LastRefreshToken { get; private set; }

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

    public async Task<SpotifyTokenRefreshResult> RefreshAccessTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref refreshCount);
        LastRefreshToken = refreshToken;
        if (RefreshGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return RefreshResult;
    }

    public Task<SpotifyUserProfileResult> GetCurrentUserAsync(string accessToken, CancellationToken cancellationToken)
    {
        ProfileRequests.Add(accessToken);
        return Task.FromResult(ProfileResult);
    }
}
