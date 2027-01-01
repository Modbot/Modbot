using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class BlueskyAnnounce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "bluesky_announce",
                table: "calendar_event",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            // An event that already posts to Bluesky keeps its one post, as a reminder only: the announcement
            // would otherwise be an extra post about dates that already have theirs.
            migrationBuilder.Sql("UPDATE calendar_event SET bluesky_announce = false WHERE publish_to_bluesky;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "bluesky_announce",
                table: "calendar_event");
        }
    }
}
