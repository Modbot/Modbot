using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class GoogleReadBack : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "google_read_at",
                table: "settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "google_read_from",
                table: "settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "google_note",
                table: "calendar_event_place",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "google_note_at",
                table: "calendar_event_place",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "google_seen_ends_at",
                table: "calendar_event_place",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "google_seen_rest",
                table: "calendar_event_place",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "google_seen_starts_at",
                table: "calendar_event_place",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "google_seen_title",
                table: "calendar_event_place",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "google_read_at",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "google_read_from",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "google_note",
                table: "calendar_event_place");

            migrationBuilder.DropColumn(
                name: "google_note_at",
                table: "calendar_event_place");

            migrationBuilder.DropColumn(
                name: "google_seen_ends_at",
                table: "calendar_event_place");

            migrationBuilder.DropColumn(
                name: "google_seen_rest",
                table: "calendar_event_place");

            migrationBuilder.DropColumn(
                name: "google_seen_starts_at",
                table: "calendar_event_place");

            migrationBuilder.DropColumn(
                name: "google_seen_title",
                table: "calendar_event_place");
        }
    }
}
