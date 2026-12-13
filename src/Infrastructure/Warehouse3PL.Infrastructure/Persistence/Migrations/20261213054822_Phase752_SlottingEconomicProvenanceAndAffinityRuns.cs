using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase752_SlottingEconomicProvenanceAndAffinityRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "applied_fx_rate",
                table: "slotting_recommendations",
                type: "numeric(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "economic_cost_basis",
                table: "slotting_recommendations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_currency_code",
                table: "slotting_recommendations",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "applied_fx_rate",
                table: "slotting_recommendation_batches",
                type: "numeric(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "economic_cost_basis",
                table: "slotting_recommendation_batches",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "fx_rate_effective_date_utc",
                table: "slotting_recommendation_batches",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_currency_code",
                table: "slotting_recommendation_batches",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "has_explicit_economic_rates",
                table: "slotting_policies",
                type: "boolean",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "product_affinity_mining_runs",
                columns: table => new
                {
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mining_batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    policy_version = table.Column<int>(type: "integer", nullable: false),
                    window_start_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    window_end_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    analysis_window_days = table.Column<int>(type: "integer", nullable: false),
                    effective_alpha_fdr = table.Column<decimal>(type: "numeric(6,4)", precision: 6, scale: 4, nullable: false),
                    min_order_count = table.Column<int>(type: "integer", nullable: false),
                    min_co_occurrence_count = table.Column<int>(type: "integer", nullable: false),
                    min_support = table.Column<decimal>(type: "numeric(8,6)", precision: 8, scale: 6, nullable: false),
                    min_confidence = table.Column<decimal>(type: "numeric(8,6)", precision: 8, scale: 6, nullable: false),
                    min_lift = table.Column<decimal>(type: "numeric(10,4)", precision: 10, scale: 4, nullable: false),
                    min_cluster_lift = table.Column<decimal>(type: "numeric(10,4)", precision: 10, scale: 4, nullable: false),
                    max_cluster_size = table.Column<int>(type: "integer", nullable: false),
                    total_qualifying_orders = table.Column<int>(type: "integer", nullable: false),
                    candidate_pairs_evaluated = table.Column<int>(type: "integer", nullable: false),
                    significant_pairs_count = table.Column<int>(type: "integer", nullable: false),
                    clusters_formed_count = table.Column<int>(type: "integer", nullable: false),
                    outcome_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    outcome_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    methodology_note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    calculated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    is_persisted_as_active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product_affinity_mining_runs", x => x.run_id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_product_affinity_mining_runs_facility_id_client_id_calculat",
                table: "product_affinity_mining_runs",
                columns: new[] { "facility_id", "client_id", "calculated_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_product_affinity_mining_runs_facility_id_client_id_is_persi",
                table: "product_affinity_mining_runs",
                columns: new[] { "facility_id", "client_id", "is_persisted_as_active", "calculated_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "product_affinity_mining_runs");

            migrationBuilder.DropColumn(
                name: "applied_fx_rate",
                table: "slotting_recommendations");

            migrationBuilder.DropColumn(
                name: "economic_cost_basis",
                table: "slotting_recommendations");

            migrationBuilder.DropColumn(
                name: "source_currency_code",
                table: "slotting_recommendations");

            migrationBuilder.DropColumn(
                name: "applied_fx_rate",
                table: "slotting_recommendation_batches");

            migrationBuilder.DropColumn(
                name: "economic_cost_basis",
                table: "slotting_recommendation_batches");

            migrationBuilder.DropColumn(
                name: "fx_rate_effective_date_utc",
                table: "slotting_recommendation_batches");

            migrationBuilder.DropColumn(
                name: "source_currency_code",
                table: "slotting_recommendation_batches");

            migrationBuilder.DropColumn(
                name: "has_explicit_economic_rates",
                table: "slotting_policies");
        }
    }
}
