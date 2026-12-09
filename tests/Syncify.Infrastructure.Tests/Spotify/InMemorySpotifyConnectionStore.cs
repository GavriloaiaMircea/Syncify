using Syncify.Application.Spotify;
using Syncify.Domain.Spotify;

namespace Syncify.Infrastructure.Tests.Spotify;

/// <summary>Stands in for the database in tests that only exercise the Spotify HTTP clients.</summary>
internal sealed class InMemorySpotifyConnectionStore : ISpotifyConnectionStore
{
    public const string RefreshToken = "stored-refresh-token";

    public SpotifyConnection? Connection { get; set; } = SpotifyConnection.Restore(
        "fakeAccount01",
        "Fake Owner",
        RefreshToken,
        ["playlist-modify-private", "playlist-read-private"],
        new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));

    public Task<SpotifyConnection?> GetCurrentAsync(CancellationToken cancellationToken) => Task.FromResult(Connection);

    public Task SaveAsync(SpotifyConnection connection, CancellationToken cancellationToken)
    {
        Connection = connection;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        Connection = null;
        return Task.CompletedTask;
    }
}
