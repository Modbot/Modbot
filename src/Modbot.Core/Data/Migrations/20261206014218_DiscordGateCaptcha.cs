using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class DiscordGateCaptcha : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "discord_gate_needs_captcha",
                table: "settings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "discord_gate_turnstile_secret_encrypted",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "discord_gate_turnstile_site_key",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "captcha_passed_at",
                table: "discord_gate_entry",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "captcha_ticket_expires_at",
                table: "discord_gate_entry",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "captcha_ticket_hash",
                table: "discord_gate_entry",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "captcha_ticket_tries",
                table: "discord_gate_entry",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "captcha_tickets",
                table: "discord_gate_entry",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "captcha_tickets_since",
                table: "discord_gate_entry",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "captcha_tries",
                table: "discord_gate_entry",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "ux_discord_gate_entry_captcha_ticket",
                table: "discord_gate_entry",
                column: "captcha_ticket_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_discord_gate_entry_captcha_ticket",
                table: "discord_gate_entry");

            migrationBuilder.DropColumn(
                name: "discord_gate_needs_captcha",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "discord_gate_turnstile_secret_encrypted",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "discord_gate_turnstile_site_key",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "captcha_passed_at",
                table: "discord_gate_entry");

            migrationBuilder.DropColumn(
                name: "captcha_ticket_expires_at",
                table: "discord_gate_entry");

            migrationBuilder.DropColumn(
                name: "captcha_ticket_hash",
                table: "discord_gate_entry");

            migrationBuilder.DropColumn(
                name: "captcha_ticket_tries",
                table: "discord_gate_entry");

            migrationBuilder.DropColumn(
                name: "captcha_tickets",
                table: "discord_gate_entry");

            migrationBuilder.DropColumn(
                name: "captcha_tickets_since",
                table: "discord_gate_entry");

            migrationBuilder.DropColumn(
                name: "captcha_tries",
                table: "discord_gate_entry");
        }
    }
}
