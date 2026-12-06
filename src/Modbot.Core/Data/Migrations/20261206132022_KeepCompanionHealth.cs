using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class KeepCompanionHealth : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "companion_error",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    level = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    area = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    what = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    times = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_companion_error", x => x.id);
                    table.ForeignKey(
                        name: "fk_companion_error_companion_device_device_id",
                        column: x => x.device_id,
                        principalTable: "companion_device",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "companion_health",
                columns: table => new
                {
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    paused = table.Column<bool>(type: "boolean", nullable: false),
                    turned_off = table.Column<bool>(type: "boolean", nullable: false),
                    closing = table.Column<bool>(type: "boolean", nullable: false),
                    log_reading = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    clips = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    microphone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    microphone_missing = table.Column<bool>(type: "boolean", nullable: false),
                    overlay = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    live_link = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    waiting = table.Column<int>(type: "integer", nullable: false),
                    quiet_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    quiet_told_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_companion_health", x => x.device_id);
                    table.ForeignKey(
                        name: "fk_companion_health_companion_device_device_id",
                        column: x => x.device_id,
                        principalTable: "companion_device",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_companion_error_at",
                table: "companion_error",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_companion_error_device_id_at",
                table: "companion_error",
                columns: new[] { "device_id", "at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "companion_error");

            migrationBuilder.DropTable(
                name: "companion_health");
        }
    }
}
