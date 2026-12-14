using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Syncify.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "resolved_by_owner",
                table: "video_matches",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "link_review_videos",
                columns: table => new
                {
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    youtube_video_id = table.Column<string>(type: "text", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_link_review_videos", x => new { x.link_id, x.youtube_video_id });
                    table.ForeignKey(
                        name: "fk_link_review_videos_playlist_links",
                        column: x => x.link_id,
                        principalTable: "playlist_links",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_link_review_videos_video_matches",
                        column: x => x.youtube_video_id,
                        principalTable: "video_matches",
                        principalColumn: "youtube_video_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "review_snapshots",
                columns: table => new
                {
                    youtube_video_id = table.Column<string>(type: "text", nullable: false),
                    video_title = table.Column<string>(type: "text", nullable: false),
                    channel_title = table.Column<string>(type: "text", nullable: true),
                    spotify_track_id = table.Column<string>(type: "text", nullable: false),
                    track_name = table.Column<string>(type: "text", nullable: false),
                    artist_names = table.Column<string[]>(type: "text[]", nullable: false),
                    duration_ms = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_review_snapshots", x => x.youtube_video_id);
                    table.ForeignKey(
                        name: "fk_review_snapshots_video_matches",
                        column: x => x.youtube_video_id,
                        principalTable: "video_matches",
                        principalColumn: "youtube_video_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_video_matches_not_resolved_while_awaiting_review",
                table: "video_matches",
                sql: "NOT (status = 'NeedsReview' AND resolved_by_owner)");

            migrationBuilder.CreateIndex(
                name: "ix_link_review_videos_youtube_video_id",
                table: "link_review_videos",
                column: "youtube_video_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "link_review_videos");

            migrationBuilder.DropTable(
                name: "review_snapshots");

            migrationBuilder.DropCheckConstraint(
                name: "ck_video_matches_not_resolved_while_awaiting_review",
                table: "video_matches");

            migrationBuilder.DropColumn(
                name: "resolved_by_owner",
                table: "video_matches");
        }
    }
}
