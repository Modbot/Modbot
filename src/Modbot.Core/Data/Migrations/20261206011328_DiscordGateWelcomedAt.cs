using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class DiscordGateWelcomedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "welcomed_at",
                table: "discord_gate_entry",
                type: "timestamp with time zone",
                nullable: true);

            // Everybody already at the gate was welcomed when they joined. A null here is a place in
            // the welcome queue, so without this they would all be welcomed a second time.
            migrationBuilder.Sql("UPDATE discord_gate_entry SET welcomed_at = joined_at;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "welcomed_at",
                table: "discord_gate_entry");
        }
    }
}
