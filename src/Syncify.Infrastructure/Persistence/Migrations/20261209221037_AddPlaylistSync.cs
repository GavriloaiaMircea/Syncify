using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Syncify.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlaylistSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "playlist_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    youtube_playlist_id = table.Column<string>(type: "text", nullable: false),
                    spotify_playlist_id = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_run_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_run_finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_run_outcome = table.Column<string>(type: "text", nullable: true),
                    last_run_added = table.Column<int>(type: "integer", nullable: true),
                    last_run_matched = table.Column<int>(type: "integer", nullable: true),
                    last_run_needs_review = table.Column<int>(type: "integer", nullable: true),
                    last_run_not_found = table.Column<int>(type: "integer", nullable: true),
                    last_run_unavailable = table.Column<int>(type: "integer", nullable: true),
                    last_run_still_to_search = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_playlist_links", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "video_matches",
                columns: table => new
                {
                    youtube_video_id = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    spotify_track_id = table.Column<string>(type: "text", nullable: true),
                    matched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_video_matches", x => x.youtube_video_id);
                    table.CheckConstraint("ck_video_matches_track_id_only_when_matched", "(status = 'Matched') = (spotify_track_id IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "playlist_link_videos",
                columns: table => new
                {
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    youtube_video_id = table.Column<string>(type: "text", nullable: false),
                    synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_playlist_link_videos", x => new { x.link_id, x.youtube_video_id });
                    table.ForeignKey(
                        name: "fk_playlist_link_videos_playlist_links",
                        column: x => x.link_id,
                        principalTable: "playlist_links",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_playlist_links_youtube_playlist_id",
                table: "playlist_links",
                column: "youtube_playlist_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "playlist_link_videos");

            migrationBuilder.DropTable(
                name: "video_matches");

            migrationBuilder.DropTable(
                name: "playlist_links");
        }
    }
}
