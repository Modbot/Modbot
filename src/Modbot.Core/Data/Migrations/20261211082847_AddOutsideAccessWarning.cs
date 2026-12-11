using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOutsideAccessWarning : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "outside_access_accepted_at",
                table: "settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "outside_access_accepted_by_user_id",
                table: "settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "outside_access_warning_version",
                table: "settings",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "outside_group_use",
                columns: table => new
                {
                    group_key = table.Column<string>(type: "text", nullable: false),
                    last_answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_outside_group_use", x => x.group_key);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "outside_group_use");

            migrationBuilder.DropColumn(
                name: "outside_access_accepted_at",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "outside_access_accepted_by_user_id",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "outside_access_warning_version",
                table: "settings");
        }
    }
}
