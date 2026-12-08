using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Syncify.Infrastructure.Persistence;

public sealed class SyncifyDbContext(DbContextOptions<SyncifyDbContext> options)
    : DbContext(options), IDataProtectionKeyContext
{
    internal DbSet<SpotifyConnectionRow> SpotifyConnections => Set<SpotifyConnectionRow>();

    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SpotifyConnectionRow>(connection =>
        {
            connection.ToTable("spotify_connection", table =>
                table.HasCheckConstraint("ck_spotify_connection_single_row", $"id = {SpotifyConnectionRow.SingletonId}"));
            connection.HasKey(c => c.Id).HasName("pk_spotify_connection");
            connection.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            connection.Property(c => c.AccountId).HasColumnName("account_id");
            connection.Property(c => c.DisplayName).HasColumnName("display_name");
            connection.Property(c => c.ProtectedRefreshToken).HasColumnName("refresh_token_protected");
            connection.Property(c => c.Scopes).HasColumnName("scopes");
            connection.Property(c => c.AuthorizedAt).HasColumnName("authorized_at");
        });

        modelBuilder.Entity<DataProtectionKey>(key =>
        {
            key.ToTable("data_protection_keys");
            key.HasKey(k => k.Id).HasName("pk_data_protection_keys");
            key.Property(k => k.Id).HasColumnName("id");
            key.Property(k => k.FriendlyName).HasColumnName("friendly_name");
            key.Property(k => k.Xml).HasColumnName("xml");
        });
    }
}
