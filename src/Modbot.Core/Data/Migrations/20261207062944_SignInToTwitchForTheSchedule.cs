using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class SignInToTwitchForTheSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "twitch_channel_kind",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "twitch_refresh_token_encrypted",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "twitch_sign_in_pending_encrypted",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "twitch_sign_in_problem",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "twitch_signed_in_login",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "twitch_token_expires_at",
                table: "settings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "twitch_token_scope",
                table: "settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "twitch_user_token_encrypted",
                table: "settings",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "twitch_channel_kind",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "twitch_refresh_token_encrypted",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "twitch_sign_in_pending_encrypted",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "twitch_sign_in_problem",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "twitch_signed_in_login",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "twitch_token_expires_at",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "twitch_token_scope",
                table: "settings");

            migrationBuilder.DropColumn(
                name: "twitch_user_token_encrypted",
                table: "settings");
        }
    }
}
