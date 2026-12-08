using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Syncify.Application.Spotify;
using Syncify.Domain.Spotify;

namespace Syncify.Infrastructure.Persistence;

internal sealed class SpotifyConnectionStore(SyncifyDbContext db, IDataProtectionProvider dataProtection)
    : ISpotifyConnectionStore
{
    // Changing this string makes every stored refresh token unreadable.
    internal const string RefreshTokenPurpose = "Syncify.SpotifyConnection.RefreshToken.v1";

    private readonly IDataProtector protector = dataProtection.CreateProtector(RefreshTokenPurpose);

    public async Task<SpotifyConnection?> GetCurrentAsync(CancellationToken cancellationToken)
    {
        var row = await db.SpotifyConnections.AsNoTracking().SingleOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : SpotifyConnection.Restore(
                row.AccountId,
                row.DisplayName,
                protector.Unprotect(row.ProtectedRefreshToken),
                row.Scopes,
                row.AuthorizedAt);
    }

    public async Task SaveAsync(SpotifyConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var protectedRefreshToken = protector.Protect(connection.RefreshToken);
        var scopes = connection.Scopes.ToArray();
        var row = await db.SpotifyConnections.SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            db.SpotifyConnections.Add(new SpotifyConnectionRow
            {
                AccountId = connection.AccountId,
                DisplayName = connection.DisplayName,
                ProtectedRefreshToken = protectedRefreshToken,
                Scopes = scopes,
                AuthorizedAt = connection.AuthorizedAt,
            });
        }
        else
        {
            row.AccountId = connection.AccountId;
            row.DisplayName = connection.DisplayName;
            row.ProtectedRefreshToken = protectedRefreshToken;
            row.Scopes = scopes;
            row.AuthorizedAt = connection.AuthorizedAt;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(CancellationToken cancellationToken) =>
        await db.SpotifyConnections.ExecuteDeleteAsync(cancellationToken);
}
