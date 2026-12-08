using Npgsql;
using Testcontainers.PostgreSql;

namespace Syncify.Infrastructure.Tests.Persistence;

/// <summary>
/// One Postgres container for the whole collection. Each test gets its own empty database in it, so tests stay
/// independent without paying for a container each.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Same image as docker-compose.yml.
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public Task InitializeAsync() => container.StartAsync();

    public Task DisposeAsync() => container.DisposeAsync().AsTask();

    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"syncify_test_{Guid.NewGuid():N}";
        await using (var connection = new NpgsqlConnection(container.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name }.ConnectionString;
    }
}
