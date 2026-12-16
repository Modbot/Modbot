using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Modbot.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFactCauseSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "cause_version",
                table: "modbot_review_run_state",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "source_fact_id",
                table: "modbot_fact_cause",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_modbot_fact_cause_source",
                table: "modbot_fact_cause",
                column: "source_fact_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_modbot_fact_cause_source",
                table: "modbot_fact_cause");

            migrationBuilder.DropColumn(
                name: "cause_version",
                table: "modbot_review_run_state");

            migrationBuilder.DropColumn(
                name: "source_fact_id",
                table: "modbot_fact_cause");
        }
    }
}
