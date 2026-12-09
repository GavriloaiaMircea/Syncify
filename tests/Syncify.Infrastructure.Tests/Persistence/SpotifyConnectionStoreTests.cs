using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Syncify.Application.Spotify;
using Syncify.Domain.Spotify;
using Syncify.Infrastructure.Persistence;

using Syncify.TestSupport;

namespace Syncify.Infrastructure.Tests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class SpotifyConnectionStoreTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string AccountId = "31abcxyzaccount";
    private const string DisplayName = "Mircea Test";
    private const string RefreshToken = "AQD-plaintext-refresh-token-value";

    // Microsecond-free, because Postgres keeps timestamps to the microsecond.
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 8, 20, 15, 30, TimeSpan.Zero));

    private string connectionString = null!;
    private ServiceProvider services = null!;

    public async Task InitializeAsync()
    {
        connectionString = await postgres.CreateDatabaseAsync();
        services = PersistenceServices.Create(connectionString);
        await services.MigrateDatabaseAsync(CancellationToken.None);
    }

    public async Task DisposeAsync() => await services.DisposeAsync();

    [Fact]
    public async Task GetCurrentAsync_NothingSaved_ReturnsNull()
    {
        var connection = await UseStoreAsync(store => store.GetCurrentAsync(CancellationToken.None));

        connection.ShouldBeNull();
    }

    [Fact]
    public async Task SaveAsync_ThenGetCurrent_RoundTripsEveryField()
    {
        var saved = NewConnection();
        await UseStoreAsync(store => store.SaveAsync(saved, CancellationToken.None));

        var loaded = await UseStoreAsync(store => store.GetCurrentAsync(CancellationToken.None));

        loaded.ShouldNotBeNull();
        loaded.AccountId.ShouldBe(AccountId);
        loaded.DisplayName.ShouldBe(DisplayName);
        loaded.RefreshToken.ShouldBe(RefreshToken);
        loaded.Scopes.ShouldBe(["playlist-modify-private", "playlist-read-private", "user-read-private"]);
        loaded.AuthorizedAt.ShouldBe(time.GetUtcNow());
        loaded.AuthorizedAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public async Task SaveAsync_NoDisplayName_RoundTripsNull()
    {
        var saved = SpotifyConnection.Authorize(AccountId, null, RefreshToken, [], time);
        await UseStoreAsync(store => store.SaveAsync(saved, CancellationToken.None));

        var loaded = await UseStoreAsync(store => store.GetCurrentAsync(CancellationToken.None));

        loaded.ShouldNotBeNull();
        loaded.DisplayName.ShouldBeNull();
        loaded.Scopes.ShouldBeEmpty();
    }

    [Fact]
    public async Task SaveAsync_AnotherAccount_ReplacesTheSingleRow()
    {
        await UseStoreAsync(store => store.SaveAsync(NewConnection(), CancellationToken.None));
        time.Advance(TimeSpan.FromDays(3));
        var second = SpotifyConnection.Authorize("other-account", "Other", "other-refresh-token", ["user-read-private"], time);

        await UseStoreAsync(store => store.SaveAsync(second, CancellationToken.None));

        (await CountRowsAsync("spotify_connection")).ShouldBe(1);
        var loaded = await UseStoreAsync(store => store.GetCurrentAsync(CancellationToken.None));
        loaded.ShouldNotBeNull();
        loaded.AccountId.ShouldBe("other-account");
        loaded.DisplayName.ShouldBe("Other");
        loaded.RefreshToken.ShouldBe("other-refresh-token");
        loaded.Scopes.ShouldBe(["user-read-private"]);
        loaded.AuthorizedAt.ShouldBe(time.GetUtcNow());
    }

    [Fact]
    public async Task SaveAsync_RotatedRefreshToken_ReplacesTokenAndKeepsAuthorizedAt()
    {
        var connection = NewConnection();
        await UseStoreAsync(store => store.SaveAsync(connection, CancellationToken.None));
        var authorizedAt = connection.AuthorizedAt;
        time.Advance(TimeSpan.FromDays(40));

        var loaded = await UseStoreAsync(store => store.GetCurrentAsync(CancellationToken.None));
        loaded!.ReplaceRefreshToken("rotated-refresh-token");
        await UseStoreAsync(store => store.SaveAsync(loaded, CancellationToken.None));

        var reloaded = await UseStoreAsync(store => store.GetCurrentAsync(CancellationToken.None));
        reloaded.ShouldNotBeNull();
        reloaded.RefreshToken.ShouldBe("rotated-refresh-token");
        reloaded.AuthorizedAt.ShouldBe(authorizedAt);
        (await CountRowsAsync("spotify_connection")).ShouldBe(1);
    }

    [Fact]
    public async Task SaveAsync_RefreshToken_IsNotStoredInPlaintext()
    {
        await UseStoreAsync(store => store.SaveAsync(NewConnection(), CancellationToken.None));

        var storedToken = await ScalarAsync<string>("SELECT refresh_token_protected FROM spotify_connection");
        var wholeRow = await ScalarAsync<string>("SELECT row_to_json(c)::text FROM spotify_connection c");

        storedToken.ShouldNotBeNullOrWhiteSpace();
        storedToken.ShouldNotContain(RefreshToken);
        wholeRow.ShouldNotContain(RefreshToken);
        wholeRow.ShouldContain(AccountId);
    }

    [Fact]
    public async Task GetCurrentAsync_AfterRestart_DecryptsWithKeysStoredInTheDatabase()
    {
        await UseStoreAsync(store => store.SaveAsync(NewConnection(), CancellationToken.None));
        (await CountRowsAsync("data_protection_keys")).ShouldBeGreaterThan(0);

        await using var restarted = PersistenceServices.Create(connectionString);
        await using var scope = restarted.CreateAsyncScope();
        var loaded = await scope.ServiceProvider.GetRequiredService<ISpotifyConnectionStore>()
            .GetCurrentAsync(CancellationToken.None);

        loaded.ShouldNotBeNull();
        loaded.RefreshToken.ShouldBe(RefreshToken);
    }

    [Fact]
    public async Task DeleteAsync_SavedConnection_LeavesNothingThatIdentifiesTheAccount()
    {
        await UseStoreAsync(store => store.SaveAsync(NewConnection(), CancellationToken.None));

        await UseStoreAsync(store => store.DeleteAsync(CancellationToken.None));

        (await UseStoreAsync(store => store.GetCurrentAsync(CancellationToken.None))).ShouldBeNull();
        var everything = await DumpAllTablesAsync();
        everything.ShouldNotContain(AccountId);
        everything.ShouldNotContain(DisplayName);
        everything.ShouldNotContain(RefreshToken);
    }

    [Fact]
    public async Task DeleteAsync_NothingSaved_DoesNothing()
    {
        await Should.NotThrowAsync(() => UseStoreAsync(store => store.DeleteAsync(CancellationToken.None)));

        (await CountRowsAsync("spotify_connection")).ShouldBe(0);
    }

    [Fact]
    public async Task SpotifyConnectionTable_SecondRow_IsRejectedByTheDatabase()
    {
        await UseStoreAsync(store => store.SaveAsync(NewConnection(), CancellationToken.None));

        var error = await Should.ThrowAsync<PostgresException>(() => ScalarAsync<object>(
            "INSERT INTO spotify_connection (id, account_id, refresh_token_protected, scopes, authorized_at) " +
            "VALUES (2, 'x', 'x', '{}', now()) RETURNING id"));

        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
    }

    private SpotifyConnection NewConnection() => SpotifyConnection.Authorize(
        AccountId,
        DisplayName,
        RefreshToken,
        ["user-read-private", "playlist-read-private", "playlist-modify-private"],
        time);

    private async Task<T> UseStoreAsync<T>(Func<ISpotifyConnectionStore, Task<T>> action)
    {
        await using var scope = services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ISpotifyConnectionStore>());
    }

    private async Task UseStoreAsync(Func<ISpotifyConnectionStore, Task> action) =>
        await UseStoreAsync(async store =>
        {
            await action(store);
            return true;
        });

    private async Task<long> CountRowsAsync(string table) =>
        await ScalarAsync<long>($"SELECT count(*) FROM {table}");

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Every row of every table in the schema, as XML text.</summary>
    private async Task<string> DumpAllTablesAsync()
    {
        return await ScalarAsync<string>(
            """
            SELECT coalesce(string_agg(
                query_to_xml(format('SELECT * FROM %I.%I', table_schema, table_name), true, false, '')::text, ''), '')
            FROM information_schema.tables
            WHERE table_schema = 'public'
            """);
    }
}
