using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase752_SlottingEconomicsAndAffinityProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "abc_provenance_note",
                table: "slotting_recommendations",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "slotting_recommendations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "economic_evaluation_reason",
                table: "slotting_recommendations",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "economic_evaluation_status",
                table: "slotting_recommendations",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "quantity",
                table: "slotting_recommendations",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "slotting_recommendation_batches",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "economic_evaluation_reason",
                table: "slotting_recommendation_batches",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "economic_evaluation_status",
                table: "slotting_recommendation_batches",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "slotting_policies",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "economic_cost_basis",
                table: "slotting_policies",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "alpha_fdr",
                table: "product_affinity_policies",
                type: "numeric(6,4)",
                precision: 6,
                scale: 4,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "abc_provenance_note",
                table: "slotting_recommendations");

            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "slotting_recommendations");

            migrationBuilder.DropColumn(
                name: "economic_evaluation_reason",
                table: "slotting_recommendations");

            migrationBuilder.DropColumn(
                name: "economic_evaluation_status",
                table: "slotting_recommendations");

            migrationBuilder.DropColumn(
                name: "quantity",
                table: "slotting_recommendations");

            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "slotting_recommendation_batches");

            migrationBuilder.DropColumn(
                name: "economic_evaluation_reason",
                table: "slotting_recommendation_batches");

            migrationBuilder.DropColumn(
                name: "economic_evaluation_status",
                table: "slotting_recommendation_batches");

            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "slotting_policies");

            migrationBuilder.DropColumn(
                name: "economic_cost_basis",
                table: "slotting_policies");

            migrationBuilder.DropColumn(
                name: "alpha_fdr",
                table: "product_affinity_policies");
        }
    }
}
