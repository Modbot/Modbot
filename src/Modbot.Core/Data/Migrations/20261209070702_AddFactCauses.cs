using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFactCauses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "modbot_fact_cause",
                columns: table => new
                {
                    fact_id = table.Column<long>(type: "bigint", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    feature = table.Column<string>(type: "text", nullable: false),
                    rule_id = table.Column<string>(type: "text", nullable: false),
                    rule_name = table.Column<string>(type: "text", nullable: false),
                    found_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_modbot_fact_cause", x => new { x.fact_id, x.occurred_at, x.feature, x.rule_id });
                });

            migrationBuilder.CreateIndex(
                name: "ix_modbot_fact_cause_fact",
                table: "modbot_fact_cause",
                columns: new[] { "fact_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ix_modbot_fact_cause_rule",
                table: "modbot_fact_cause",
                columns: new[] { "feature", "rule_id", "occurred_at" },
                descending: new[] { false, false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "modbot_fact_cause");
        }
    }
}
