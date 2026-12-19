using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBanLimits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ban_limits_channel_id",
                table: "settings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ban_limits_on",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "ban_limits_per_day",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<int>(
                name: "ban_limits_per_hour",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 10);

            migrationBuilder.AddColumn<bool>(
                name: "ban_limits_removes_roles",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "ban_limit_ban",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    person_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    source_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ban_limit_ban", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "ban_limit_person",
                columns: table => new
                {
                    person_key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    display_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    cleared_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    locked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    locked_why = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    locked_count = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ban_limit_person", x => x.person_key);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ban_limit_ban_person_at",
                table: "ban_limit_ban",
                columns: new[] { "person_key", "at" });

            migrationBuilder.CreateIndex(
                name: "ux_ban_limit_ban_source_key",
                table: "ban_limit_ban",
                column: "source_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ban_limit_ban");

            migrationBuilder.DropTable(
                name: "ban_limit_person");

            migrationBuilder.DropColumn(
                name: "ban_limits_channel_id",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "ban_limits_on",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "ban_limits_per_day",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "ban_limits_per_hour",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "ban_limits_removes_roles",
                table: "settings");
        }
    }
}
