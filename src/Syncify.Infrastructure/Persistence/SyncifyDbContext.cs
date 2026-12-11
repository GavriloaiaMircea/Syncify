using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Syncify.Domain.Sync;

namespace Syncify.Infrastructure.Persistence;

public sealed class SyncifyDbContext(DbContextOptions<SyncifyDbContext> options)
    : DbContext(options), IDataProtectionKeyContext
{
    internal DbSet<SpotifyConnectionRow> SpotifyConnections => Set<SpotifyConnectionRow>();

    internal DbSet<PlaylistLinkRow> PlaylistLinks => Set<PlaylistLinkRow>();

    internal DbSet<PlaylistLinkVideoRow> PlaylistLinkVideos => Set<PlaylistLinkVideoRow>();

    internal DbSet<VideoMatchRow> VideoMatches => Set<VideoMatchRow>();

    internal DbSet<ReviewSnapshotRow> ReviewSnapshots => Set<ReviewSnapshotRow>();

    internal DbSet<LinkReviewVideoRow> LinkReviewVideos => Set<LinkReviewVideoRow>();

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

        modelBuilder.Entity<PlaylistLinkRow>(link =>
        {
            link.ToTable("playlist_links");
            link.HasKey(l => l.Id).HasName("pk_playlist_links");
            link.Property(l => l.Id).HasColumnName("id").ValueGeneratedNever();
            link.Property(l => l.YouTubePlaylistId).HasColumnName("youtube_playlist_id");
            link.Property(l => l.SpotifyPlaylistId).HasColumnName("spotify_playlist_id");
            link.Property(l => l.CreatedAt).HasColumnName("created_at");
            link.Property(l => l.LastRunStartedAt).HasColumnName("last_run_started_at");
            link.Property(l => l.LastRunFinishedAt).HasColumnName("last_run_finished_at");
            link.Property(l => l.LastRunOutcome).HasColumnName("last_run_outcome").HasConversion<string>();
            link.Property(l => l.LastRunAdded).HasColumnName("last_run_added");
            link.Property(l => l.LastRunMatched).HasColumnName("last_run_matched");
            link.Property(l => l.LastRunNeedsReview).HasColumnName("last_run_needs_review");
            link.Property(l => l.LastRunNotFound).HasColumnName("last_run_not_found");
            link.Property(l => l.LastRunUnavailable).HasColumnName("last_run_unavailable");
            link.Property(l => l.LastRunStillToSearch).HasColumnName("last_run_still_to_search");
            link.Property(l => l.RetryNotBefore).HasColumnName("retry_not_before");

            // Linking the same YouTube playlist twice returns the existing link; the index makes a second row impossible.
            link.HasIndex(l => l.YouTubePlaylistId).IsUnique().HasDatabaseName("ux_playlist_links_youtube_playlist_id");

            link.HasMany(l => l.SyncedVideos)
                .WithOne()
                .HasForeignKey(v => v.LinkId)
                .HasConstraintName("fk_playlist_link_videos_playlist_links")
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlaylistLinkVideoRow>(video =>
        {
            video.ToTable("playlist_link_videos");
            video.HasKey(v => new { v.LinkId, v.YouTubeVideoId }).HasName("pk_playlist_link_videos");
            video.Property(v => v.LinkId).HasColumnName("link_id");
            video.Property(v => v.YouTubeVideoId).HasColumnName("youtube_video_id");
            video.Property(v => v.SyncedAt).HasColumnName("synced_at");
        });

        modelBuilder.Entity<VideoMatchRow>(match =>
        {
            match.ToTable("video_matches", table =>
            {
                table.HasCheckConstraint(
                    "ck_video_matches_track_id_only_when_matched",
                    $"(status = '{nameof(VideoMatchStatus.Matched)}') = (spotify_track_id IS NOT NULL)");
                table.HasCheckConstraint(
                    "ck_video_matches_not_resolved_while_awaiting_review",
                    $"NOT (status = '{nameof(VideoMatchStatus.NeedsReview)}' AND resolved_by_owner)");
            });
            match.HasKey(m => m.YouTubeVideoId).HasName("pk_video_matches");
            match.Property(m => m.YouTubeVideoId).HasColumnName("youtube_video_id");
            match.Property(m => m.Status).HasColumnName("status").HasConversion<string>();
            match.Property(m => m.SpotifyTrackId).HasColumnName("spotify_track_id");
            match.Property(m => m.MatchedAt).HasColumnName("matched_at");
            match.Property(m => m.ResolvedByOwner).HasColumnName("resolved_by_owner");
        });

        modelBuilder.Entity<ReviewSnapshotRow>(snapshot =>
        {
            snapshot.ToTable("review_snapshots");
            snapshot.HasKey(s => s.YouTubeVideoId).HasName("pk_review_snapshots");
            snapshot.Property(s => s.YouTubeVideoId).HasColumnName("youtube_video_id");
            snapshot.Property(s => s.VideoTitle).HasColumnName("video_title");
            snapshot.Property(s => s.ChannelTitle).HasColumnName("channel_title");
            snapshot.Property(s => s.SpotifyTrackId).HasColumnName("spotify_track_id");
            snapshot.Property(s => s.TrackName).HasColumnName("track_name");
            snapshot.Property(s => s.ArtistNames).HasColumnName("artist_names");
            snapshot.Property(s => s.DurationMs).HasColumnName("duration_ms");

            // Deleting the match (disconnect) deletes its snapshot.
            snapshot.HasOne<VideoMatchRow>()
                .WithOne()
                .HasForeignKey<ReviewSnapshotRow>(s => s.YouTubeVideoId)
                .HasConstraintName("fk_review_snapshots_video_matches")
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LinkReviewVideoRow>(video =>
        {
            video.ToTable("link_review_videos");
            video.HasKey(v => new { v.LinkId, v.YouTubeVideoId }).HasName("pk_link_review_videos");
            video.Property(v => v.LinkId).HasColumnName("link_id");
            video.Property(v => v.YouTubeVideoId).HasColumnName("youtube_video_id");
            video.Property(v => v.Position).HasColumnName("position");
            video.HasIndex(v => v.YouTubeVideoId).HasDatabaseName("ix_link_review_videos_youtube_video_id");

            video.HasOne<PlaylistLinkRow>()
                .WithMany()
                .HasForeignKey(v => v.LinkId)
                .HasConstraintName("fk_link_review_videos_playlist_links")
                .OnDelete(DeleteBehavior.Cascade);
            video.HasOne<VideoMatchRow>()
                .WithMany()
                .HasForeignKey(v => v.YouTubeVideoId)
                .HasConstraintName("fk_link_review_videos_video_matches")
                .OnDelete(DeleteBehavior.Cascade);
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
