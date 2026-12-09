using Syncify.Application.Spotify;
using Syncify.Domain.Spotify;

namespace Syncify.Application.Tests.Fakes;

internal sealed class FakeSpotifyConnectionStore : ISpotifyConnectionStore
{
    public SpotifyConnection? Connection { get; set; }

    public int Saves { get; private set; }

    public Task<SpotifyConnection?> GetCurrentAsync(CancellationToken cancellationToken) => Task.FromResult(Connection);

    public Task SaveAsync(SpotifyConnection connection, CancellationToken cancellationToken)
    {
        Connection = connection;
        Saves++;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(CancellationToken cancellationToken)
    {
        Connection = null;
        return Task.CompletedTask;
    }
}
