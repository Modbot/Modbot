using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBackups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "backups_at_hour",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<string>(
                name: "backups_every",
                table: "settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "day");

            migrationBuilder.AddColumn<string>(
                name: "backups_folder",
                table: "settings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "backups_keep",
                table: "settings",
                type: "integer",
                nullable: false,
                defaultValue: 14);

            migrationBuilder.AddColumn<bool>(
                name: "backups_on",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "backups_on_since",
                table: "settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "backups_recovery_key_made_at",
                table: "settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "backups_recovery_key_saved_at",
                table: "settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "backups_recovery_key_saved_by",
                table: "settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "backups_recovery_public_key",
                table: "settings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "backups_where",
                table: "settings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "automatic");

            migrationBuilder.CreateTable(
                name: "backup_run",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    manual = table.Column<bool>(type: "boolean", nullable: false),
                    file_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    place = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    bytes = table.Column<long>(type: "bigint", nullable: true),
                    checked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    check_result = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    restore_test_result = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    restore_test_passed = table.Column<bool>(type: "boolean", nullable: true),
                    error = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    migration_id = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    app_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_backup_run", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_backup_run_started_at",
                table: "backup_run",
                column: "started_at");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "backup_run");

            migrationBuilder.DropColumn(
                name: "backups_at_hour",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_every",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_folder",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_keep",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_on",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_on_since",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_recovery_key_made_at",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_recovery_key_saved_at",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_recovery_key_saved_by",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_recovery_public_key",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_where",
                table: "settings");
        }
    }
}
