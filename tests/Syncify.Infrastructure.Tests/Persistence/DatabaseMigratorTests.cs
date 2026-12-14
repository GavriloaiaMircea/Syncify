using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Syncify.Infrastructure.Persistence;

using Syncify.TestSupport;

namespace Syncify.Infrastructure.Tests.Persistence;

[Collection(PostgresCollection.Name)]
public sealed class DatabaseMigratorTests(PostgresFixture postgres)
{
    [Fact]
    public async Task MigrateDatabaseAsync_EmptyDatabase_CreatesTheSchema()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var services = PersistenceServices.Create(connectionString);

        await services.MigrateDatabaseAsync(CancellationToken.None);

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SyncifyDbContext>();
        (await db.Database.GetPendingMigrationsAsync()).ShouldBeEmpty();
        (await db.Database.GetAppliedMigrationsAsync()).ShouldNotBeEmpty();
        (await TableNamesAsync(connectionString)).ShouldBe(
            ["__EFMigrationsHistory", "data_protection_keys", "spotify_connection", "playlist_links", "playlist_link_videos", "video_matches", "review_snapshots", "link_review_videos"],
            ignoreOrder: true);
    }

    [Fact]
    public async Task MigrateDatabaseAsync_AlreadyMigrated_DoesNothing()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var services = PersistenceServices.Create(connectionString);
        await services.MigrateDatabaseAsync(CancellationToken.None);

        await Should.NotThrowAsync(() => services.MigrateDatabaseAsync(CancellationToken.None));
    }

    private static async Task<List<string>> TableNamesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'", connection);
        await using var reader = await command.ExecuteReaderAsync();

        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
