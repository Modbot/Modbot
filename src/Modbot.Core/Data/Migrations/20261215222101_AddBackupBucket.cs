using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBackupBucket : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "backups_s3access_key_id",
                table: "settings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "backups_s3bucket",
                table: "settings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "backups_s3endpoint",
                table: "settings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "backups_s3prefix",
                table: "settings",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "backups_s3region",
                table: "settings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "backups_s3secret_access_key_encrypted",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "backups_s3use_path_style",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "backups_s3access_key_id",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_s3bucket",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_s3endpoint",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_s3prefix",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_s3region",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_s3secret_access_key_encrypted",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "backups_s3use_path_style",
                table: "settings");
        }
    }
}
