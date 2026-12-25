using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM2_5_R01_R04_Remediation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "source_stock_on_hand_id",
                table: "replenishment_tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "applied_policy_config_revision",
                table: "cycle_count_items",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "has_policy_snapshot",
                table: "cycle_count_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "snapshot_absolute_qty_tolerance",
                table: "cycle_count_items",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "snapshot_allow_auto_reconcile_within_tolerance",
                table: "cycle_count_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "snapshot_max_recount_attempts",
                table: "cycle_count_items",
                type: "integer",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<decimal>(
                name: "snapshot_percentage_tolerance",
                table: "cycle_count_items",
                type: "numeric(9,4)",
                precision: 9,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "snapshot_recount_threshold_qty",
                table: "cycle_count_items",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "snapshot_require_blind_count",
                table: "cycle_count_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "snapshot_require_supervisor_approval",
                table: "cycle_count_items",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "snapshot_tolerance_combination_mode",
                table: "cycle_count_items",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "EitherWithinTolerance");

            migrationBuilder.AddColumn<Guid>(
                name: "stock_on_hand_id",
                table: "cycle_count_items",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "source_stock_on_hand_id",
                table: "replenishment_tasks");

            migrationBuilder.DropColumn(
                name: "applied_policy_config_revision",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "has_policy_snapshot",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "snapshot_absolute_qty_tolerance",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "snapshot_allow_auto_reconcile_within_tolerance",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "snapshot_max_recount_attempts",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "snapshot_percentage_tolerance",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "snapshot_recount_threshold_qty",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "snapshot_require_blind_count",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "snapshot_require_supervisor_approval",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "snapshot_tolerance_combination_mode",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "stock_on_hand_id",
                table: "cycle_count_items");
        }
    }
}
