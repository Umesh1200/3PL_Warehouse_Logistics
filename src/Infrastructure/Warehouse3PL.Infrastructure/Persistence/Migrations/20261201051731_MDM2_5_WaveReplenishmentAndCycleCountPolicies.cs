using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM2_5_WaveReplenishmentAndCycleCountPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "applied_policy_id",
                table: "cycle_counts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_blind_count",
                table: "cycle_counts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "applied_policy_id",
                table: "cycle_count_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "recount_count",
                table: "cycle_count_items",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "requires_recount",
                table: "cycle_count_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "cycle_count_policies",
                columns: table => new
                {
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_scope = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    zone_id = table.Column<Guid>(type: "uuid", nullable: true),
                    item_category_id = table.Column<int>(type: "integer", nullable: true),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    count_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    abc_class_a_count_interval_days = table.Column<int>(type: "integer", nullable: false, defaultValue: 30),
                    abc_class_b_count_interval_days = table.Column<int>(type: "integer", nullable: false, defaultValue: 90),
                    abc_class_c_count_interval_days = table.Column<int>(type: "integer", nullable: false, defaultValue: 180),
                    require_blind_count = table.Column<bool>(type: "boolean", nullable: false),
                    absolute_qty_tolerance = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    percentage_tolerance = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    tolerance_combination_mode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    recount_threshold_qty = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    max_recount_attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 2),
                    require_supervisor_approval = table.Column<bool>(type: "boolean", nullable: false),
                    allow_auto_reconcile_within_tolerance = table.Column<bool>(type: "boolean", nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false, defaultValue: 100),
                    effective_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    effective_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    config_revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cycle_count_policies", x => x.policy_id);
                    table.CheckConstraint("ck_cycle_count_policies_effective_dates", "effective_to_utc IS NULL OR effective_to_utc >= effective_from_utc");
                    table.CheckConstraint("ck_cycle_count_policies_scope_client", "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
                    table.CheckConstraint("ck_cycle_count_policies_tolerances", "abc_class_a_count_interval_days > 0 AND abc_class_b_count_interval_days > 0 AND abc_class_c_count_interval_days > 0 AND absolute_qty_tolerance >= 0 AND percentage_tolerance >= 0 AND percentage_tolerance <= 100 AND (recount_threshold_qty IS NULL OR recount_threshold_qty >= 0) AND max_recount_attempts >= 0");
                    table.ForeignKey(
                        name: "fk_cycle_count_policies_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cycle_count_policies_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cycle_count_policies_item_categories_item_category_id",
                        column: x => x.item_category_id,
                        principalTable: "item_categories",
                        principalColumn: "category_id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_cycle_count_policies_items_item_id",
                        column: x => x.item_id,
                        principalTable: "items",
                        principalColumn: "item_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_cycle_count_policies_warehouse_zones_zone_id",
                        column: x => x.zone_id,
                        principalTable: "warehouse_zones",
                        principalColumn: "zone_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "replenishment_policies",
                columns: table => new
                {
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_scope = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_category_id = table.Column<int>(type: "integer", nullable: true),
                    item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_zone_id = table.Column<Guid>(type: "uuid", nullable: true),
                    destination_zone_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    min_forward_pick_qty = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    max_forward_pick_qty = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    trigger_threshold_qty = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    replenishment_qty = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    rounding_strategy = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    execution_mode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false, defaultValue: 100),
                    effective_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    effective_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    config_revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_replenishment_policies", x => x.policy_id);
                    table.CheckConstraint("ck_replenishment_policies_effective_dates", "effective_to_utc IS NULL OR effective_to_utc >= effective_from_utc");
                    table.CheckConstraint("ck_replenishment_policies_scope_client", "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
                    table.CheckConstraint("ck_replenishment_policies_thresholds", "min_forward_pick_qty >= 0 AND max_forward_pick_qty > 0 AND max_forward_pick_qty >= min_forward_pick_qty AND trigger_threshold_qty >= min_forward_pick_qty AND trigger_threshold_qty <= max_forward_pick_qty AND (replenishment_qty IS NULL OR replenishment_qty > 0)");
                    table.ForeignKey(
                        name: "fk_replenishment_policies_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_policies_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_policies_item_categories_item_category_id",
                        column: x => x.item_category_id,
                        principalTable: "item_categories",
                        principalColumn: "category_id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_replenishment_policies_items_item_id",
                        column: x => x.item_id,
                        principalTable: "items",
                        principalColumn: "item_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_policies_warehouse_zones_destination_zone_id",
                        column: x => x.destination_zone_id,
                        principalTable: "warehouse_zones",
                        principalColumn: "zone_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_policies_warehouse_zones_source_zone_id",
                        column: x => x.source_zone_id,
                        principalTable: "warehouse_zones",
                        principalColumn: "zone_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "wave_policies",
                columns: table => new
                {
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_scope = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    default_wave_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    allowed_wave_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    max_orders_per_wave = table.Column<int>(type: "integer", nullable: false, defaultValue: 20),
                    max_order_lines_per_wave = table.Column<int>(type: "integer", nullable: true),
                    max_units_per_wave = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    grouping_criteria = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    allow_partial_allocated_orders = table.Column<bool>(type: "boolean", nullable: false),
                    auto_release_on_create = table.Column<bool>(type: "boolean", nullable: false),
                    shipping_cutoff_time_utc = table.Column<TimeSpan>(type: "interval", nullable: true),
                    picking_method = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false, defaultValue: 100),
                    effective_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    effective_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    config_revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_wave_policies", x => x.policy_id);
                    table.CheckConstraint("ck_wave_policies_effective_dates", "effective_to_utc IS NULL OR effective_to_utc >= effective_from_utc");
                    table.CheckConstraint("ck_wave_policies_limits", "max_orders_per_wave > 0 AND (max_order_lines_per_wave IS NULL OR max_order_lines_per_wave > 0) AND (max_units_per_wave IS NULL OR max_units_per_wave > 0)");
                    table.CheckConstraint("ck_wave_policies_scope_client", "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_wave_policies_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_wave_policies_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "replenishment_tasks",
                columns: table => new
                {
                    task_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    replenishment_policy_id = table.Column<Guid>(type: "uuid", nullable: true),
                    item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    lot_id = table.Column<Guid>(type: "uuid", nullable: true),
                    requested_qty = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    executed_qty = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    priority = table.Column<int>(type: "integer", nullable: false, defaultValue: 100),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    completed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_replenishment_tasks", x => x.task_id);
                    table.CheckConstraint("ck_replenishment_tasks_locations", "source_location_id <> destination_location_id");
                    table.CheckConstraint("ck_replenishment_tasks_qty", "requested_qty > 0 AND executed_qty >= 0 AND executed_qty <= requested_qty");
                    table.ForeignKey(
                        name: "fk_replenishment_tasks_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_tasks_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_tasks_inventory_lots_lot_id",
                        column: x => x.lot_id,
                        principalTable: "inventory_lots",
                        principalColumn: "lot_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_tasks_items_item_id",
                        column: x => x.item_id,
                        principalTable: "items",
                        principalColumn: "item_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_tasks_locations_destination_location_id",
                        column: x => x.destination_location_id,
                        principalTable: "locations",
                        principalColumn: "location_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_tasks_locations_source_location_id",
                        column: x => x.source_location_id,
                        principalTable: "locations",
                        principalColumn: "location_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_replenishment_tasks_replenishment_policies_replenishment_po",
                        column: x => x.replenishment_policy_id,
                        principalTable: "replenishment_policies",
                        principalColumn: "policy_id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cycle_count_policies_client_id",
                table: "cycle_count_policies",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_cycle_count_policies_item_category_id",
                table: "cycle_count_policies",
                column: "item_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_cycle_count_policies_item_id",
                table: "cycle_count_policies",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_cycle_count_policies_zone_id",
                table: "cycle_count_policies",
                column: "zone_id");

            migrationBuilder.Sql(@"
CREATE UNIQUE INDEX ux_cycle_count_policies_scope_active
    ON cycle_count_policies (facility_id, client_id, zone_id, item_category_id, item_id)
    NULLS NOT DISTINCT
    WHERE is_active = TRUE AND is_deleted = FALSE;");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_policies_client_id",
                table: "replenishment_policies",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_policies_destination_zone_id",
                table: "replenishment_policies",
                column: "destination_zone_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_policies_item_category_id",
                table: "replenishment_policies",
                column: "item_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_policies_item_id",
                table: "replenishment_policies",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_policies_source_zone_id",
                table: "replenishment_policies",
                column: "source_zone_id");

            migrationBuilder.Sql(@"
CREATE UNIQUE INDEX ux_replenishment_policies_scope_active
    ON replenishment_policies (facility_id, client_id, item_category_id, item_id)
    NULLS NOT DISTINCT
    WHERE is_active = TRUE AND is_deleted = FALSE;");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_tasks_client_id",
                table: "replenishment_tasks",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_tasks_destination_location_id",
                table: "replenishment_tasks",
                column: "destination_location_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_tasks_item_id",
                table: "replenishment_tasks",
                column: "item_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_tasks_lot_id",
                table: "replenishment_tasks",
                column: "lot_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_tasks_replenishment_policy_id",
                table: "replenishment_tasks",
                column: "replenishment_policy_id");

            migrationBuilder.CreateIndex(
                name: "ix_replenishment_tasks_source_location_id",
                table: "replenishment_tasks",
                column: "source_location_id");

            migrationBuilder.CreateIndex(
                name: "ux_replenishment_tasks_open_commitment",
                table: "replenishment_tasks",
                columns: new[] { "facility_id", "client_id", "item_id", "destination_location_id" },
                unique: true,
                filter: "is_deleted = FALSE AND status IN ('PendingApproval', 'Approved')");

            migrationBuilder.CreateIndex(
                name: "ix_wave_policies_client_id",
                table: "wave_policies",
                column: "client_id");

            migrationBuilder.Sql(@"
CREATE UNIQUE INDEX ux_wave_policies_scope_active
    ON wave_policies (facility_id, client_id)
    NULLS NOT DISTINCT
    WHERE is_active = TRUE AND is_deleted = FALSE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cycle_count_policies");

            migrationBuilder.DropTable(
                name: "replenishment_tasks");

            migrationBuilder.DropTable(
                name: "wave_policies");

            migrationBuilder.DropTable(
                name: "replenishment_policies");

            migrationBuilder.DropColumn(
                name: "applied_policy_id",
                table: "cycle_counts");

            migrationBuilder.DropColumn(
                name: "is_blind_count",
                table: "cycle_counts");

            migrationBuilder.DropColumn(
                name: "applied_policy_id",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "recount_count",
                table: "cycle_count_items");

            migrationBuilder.DropColumn(
                name: "requires_recount",
                table: "cycle_count_items");
        }
    }
}
