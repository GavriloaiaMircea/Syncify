using Syncify.Application.Spotify;
using Syncify.Domain.Spotify;

namespace Syncify.Application.Tests.Fakes;

internal sealed class FakeSpotifyConnectionStore : ISpotifyConnectionStore
{
    public SpotifyConnection? Connection { get; set; }

    /// <summary>Thrown by <see cref="GetCurrentAsync"/> when set, e.g. to stand for a token that cannot be decrypted.</summary>
    public Exception? ReadError { get; set; }

    public int Saves { get; private set; }

    /// <summary>The refresh token of every save, in order.</summary>
    public List<string> SavedRefreshTokens { get; } = [];

    public int Deletes { get; private set; }

    public Task<SpotifyConnection?> GetCurrentAsync(CancellationToken cancellationToken) =>
        ReadError is { } error ? Task.FromException<SpotifyConnection?>(error) : Task.FromResult(Connection);

    public Task SaveAsync(SpotifyConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Connection = connection;
        Saves++;
        SavedRefreshTokens.Add(connection.RefreshToken);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Connection = null;
        ReadError = null;
        Deletes++;
        return Task.CompletedTask;
    }
}
