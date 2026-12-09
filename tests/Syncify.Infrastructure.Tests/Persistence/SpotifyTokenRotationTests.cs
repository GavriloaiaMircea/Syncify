using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Syncify.Application.Spotify;
using Syncify.Application.Spotify.Login;
using Syncify.Domain.Spotify;
using Syncify.Infrastructure.Persistence;
using Syncify.TestSupport;

namespace Syncify.Infrastructure.Tests.Persistence;

/// <summary>The token refresh use case against the real connection store and Data Protection keys in Postgres.</summary>
[Collection(PostgresCollection.Name)]
public sealed class SpotifyTokenRotationTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string OriginalRefreshToken = "AQD-original-refresh-token";
    private const string RotatedRefreshToken = "AQD-rotated-refresh-token";

    private static readonly DateTimeOffset AuthorizedAt = new(2026, 11, 2, 8, 0, 0, TimeSpan.Zero);

    private readonly StubLoginClient spotify = new();
    private string connectionString = null!;
    private ServiceProvider services = null!;

    public async Task InitializeAsync()
    {
        connectionString = await postgres.CreateDatabaseAsync();
        services = PersistenceServices.Create(connectionString, replace => replace.Replace(
            ServiceDescriptor.Singleton<ISpotifyLoginClient>(spotify)));
        await services.MigrateDatabaseAsync(CancellationToken.None);

        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISpotifyConnectionStore>().SaveAsync(
            SpotifyConnection.Restore("account", "Owner", OriginalRefreshToken, ["playlist-modify-private"], AuthorizedAt),
            CancellationToken.None);
    }

    public async Task DisposeAsync() => await services.DisposeAsync();

    [Fact]
    public async Task GetAccessTokenAsync_RefreshTokenRotated_SavesTheNewTokenEncryptedAndKeepsAuthorizedAt()
    {
        var protectedBefore = await ScalarAsync<string>("SELECT refresh_token_protected FROM spotify_connection");
        spotify.Result = SpotifyTokenRefreshResult.Success(
            new SpotifyRefreshedTokens("access", AuthorizedAt.AddDays(40), RotatedRefreshToken));

        var result = await GetAccessTokenAsync();

        result.IsSuccess.ShouldBeTrue();
        spotify.SentRefreshToken.ShouldBe(OriginalRefreshToken);

        var protectedAfter = await ScalarAsync<string>("SELECT refresh_token_protected FROM spotify_connection");
        protectedAfter.ShouldNotBe(protectedBefore);
        protectedAfter.ShouldNotContain(RotatedRefreshToken);
        (await ScalarAsync<string>("SELECT row_to_json(c)::text FROM spotify_connection c")).ShouldNotContain(RotatedRefreshToken);

        await using var scope = services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<ISpotifyConnectionStore>().GetCurrentAsync(CancellationToken.None);
        stored.ShouldNotBeNull();
        stored.RefreshToken.ShouldBe(RotatedRefreshToken);
        stored.AuthorizedAt.ShouldBe(AuthorizedAt);
    }

    [Fact]
    public async Task GetAccessTokenAsync_StoredTokenCannotBeDecrypted_DeletesTheConnection()
    {
        await ScalarAsync<object>("UPDATE spotify_connection SET refresh_token_protected = 'CfDJ8-not-a-valid-payload' RETURNING id");

        var result = await GetAccessTokenAsync();

        result.Status.ShouldBe(SpotifyAccessTokenStatus.ReconnectRequired);
        (await ScalarAsync<long>("SELECT count(*) FROM spotify_connection")).ShouldBe(0);
        spotify.SentRefreshToken.ShouldBeNull();
    }

    [Fact]
    public async Task GetStatusAsync_StoredTokenCannotBeDecrypted_DeletesTheConnectionAndReturnsNotConnected()
    {
        await ScalarAsync<object>("UPDATE spotify_connection SET refresh_token_protected = 'CfDJ8-not-a-valid-payload' RETURNING id");

        await using var scope = services.CreateAsyncScope();
        var status = await scope.ServiceProvider.GetRequiredService<SpotifyConnectionService>().GetStatusAsync(CancellationToken.None);

        status.ShouldBe(SpotifyConnectionStatus.NotConnected);
        (await ScalarAsync<long>("SELECT count(*) FROM spotify_connection")).ShouldBe(0);
    }

    private async Task<SpotifyAccessTokenResult> GetAccessTokenAsync()
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SpotifyUserTokenService>().GetAccessTokenAsync(CancellationToken.None);
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private sealed class StubLoginClient : ISpotifyLoginClient
    {
        public SpotifyTokenRefreshResult Result { get; set; } = SpotifyTokenRefreshResult.Rejected();

        public string? SentRefreshToken { get; private set; }

        public Uri BuildAuthorizeUri(string state, string codeChallenge, IReadOnlyList<string> scopes) =>
            throw new NotSupportedException();

        public Task<SpotifyCodeExchangeResult> ExchangeCodeAsync(string code, string codeVerifier, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<SpotifyTokenRefreshResult> RefreshAccessTokenAsync(string refreshToken, CancellationToken cancellationToken)
        {
            SentRefreshToken = refreshToken;
            return Task.FromResult(Result);
        }

        public Task<SpotifyUserProfileResult> GetCurrentUserAsync(string accessToken, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
