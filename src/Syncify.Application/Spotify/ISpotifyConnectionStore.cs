using Syncify.Domain.Spotify;

namespace Syncify.Application.Spotify;

/// <summary>
/// Keeps the single connected Spotify account.
/// </summary>
public interface ISpotifyConnectionStore
{
    /// <summary>The connected account, or <see langword="null"/> when no account is connected.</summary>
    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// The stored refresh token cannot be decrypted, e.g. because the encryption keys were lost.
    /// </exception>
    Task<SpotifyConnection?> GetCurrentAsync(CancellationToken cancellationToken);

    /// <summary>Stores the connection, replacing any connection stored before, even one for another account.</summary>
    Task SaveAsync(SpotifyConnection connection, CancellationToken cancellationToken);

    /// <summary>Removes the connection and everything stored about the account. Does nothing when none is stored.</summary>
    Task DeleteAsync(CancellationToken cancellationToken);
}
