using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM2_4_AllocationPutawayMdm04R05AndPickingPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM allocation_policies
        WHERE is_active = TRUE
        GROUP BY facility_id, client_id, item_category_id
        HAVING COUNT(*) > 1
    ) THEN
        RAISE EXCEPTION 'MDM-2.4 migration preflight failed: duplicate active allocation_policies exist for the same (facility_id, client_id, item_category_id) scope.';
    END IF;
END $$;");

            migrationBuilder.DropIndex(
                name: "ix_putaway_strategy_rules_facility_id_sequence",
                table: "putaway_strategy_rules");

            migrationBuilder.DropIndex(
                name: "ix_allocation_policies_client_id_facility_id_item_category_id",
                table: "allocation_policies");

            migrationBuilder.DropIndex(
                name: "ix_allocation_policies_facility_id",
                table: "allocation_policies");

            migrationBuilder.AddColumn<string>(
                name: "allowed_hazard_classes_csv",
                table: "warehouse_zones",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_hazmat_approved",
                table: "warehouse_zones",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "policy_scope",
                table: "slotting_policies",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "FacilityDefault");

            migrationBuilder.AlterColumn<Guid>(
                name: "client_id",
                table: "putaway_strategy_rules",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<int>(
                name: "config_revision",
                table: "putaway_strategy_rules",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "effective_from_utc",
                table: "putaway_strategy_rules",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "effective_to_utc",
                table: "putaway_strategy_rules",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "item_category_id",
                table: "putaway_strategy_rules",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "policy_scope",
                table: "putaway_strategy_rules",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "ClientOverride");

            migrationBuilder.AddColumn<string>(
                name: "preferred_location_type",
                table: "putaway_strategy_rules",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "preferred_zone_id",
                table: "putaway_strategy_rules",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "policy_scope",
                table: "product_affinity_policies",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "FacilityDefault");

            migrationBuilder.AddColumn<string>(
                name: "allowed_hazard_classes_csv",
                table: "location_storage_profiles",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_hazmat_approved",
                table: "location_storage_profiles",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AlterColumn<Guid>(
                name: "client_id",
                table: "allocation_policies",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<int>(
                name: "config_revision",
                table: "allocation_policies",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "effective_from_utc",
                table: "allocation_policies",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<DateTime>(
                name: "effective_to_utc",
                table: "allocation_policies",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "policy_scope",
                table: "allocation_policies",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "ClientOverride");

            migrationBuilder.AddColumn<int>(
                name: "priority",
                table: "allocation_policies",
                type: "integer",
                nullable: false,
                defaultValue: 100);

            migrationBuilder.CreateTable(
                name: "picking_policies",
                columns: table => new
                {
                    policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    policy_scope = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "FacilityDefault"),
                    item_category_id = table.Column<int>(type: "integer", nullable: true),
                    priority = table.Column<int>(type: "integer", nullable: false, defaultValue: 100),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    route_mode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    picking_method = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    require_item_scan_verification = table.Column<bool>(type: "boolean", nullable: false),
                    require_location_scan_verification = table.Column<bool>(type: "boolean", nullable: false),
                    require_lot_scan_verification = table.Column<bool>(type: "boolean", nullable: false),
                    enforce_fefo_for_expiring_lots = table.Column<bool>(type: "boolean", nullable: false),
                    allow_short_pick = table.Column<bool>(type: "boolean", nullable: false),
                    short_pick_auto_lock_threshold = table.Column<decimal>(type: "numeric(14,4)", precision: 14, scale: 4, nullable: false, defaultValue: 10m),
                    allow_supervisor_override = table.Column<bool>(type: "boolean", nullable: false),
                    require_supervisor_override_reason = table.Column<bool>(type: "boolean", nullable: false),
                    effective_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    effective_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    config_revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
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
                    table.PrimaryKey("pk_picking_policies", x => x.policy_id);
                    table.CheckConstraint("ck_picking_policies_effective_dates", "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");
                    table.CheckConstraint("ck_picking_policies_scope_client", "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
                    table.CheckConstraint("ck_picking_policies_short_pick_nonneg", "short_pick_auto_lock_threshold >= 0");
                    table.ForeignKey(
                        name: "fk_picking_policies_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_picking_policies_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_picking_policies_item_categories_item_category_id",
                        column: x => x.item_category_id,
                        principalTable: "item_categories",
                        principalColumn: "category_id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_slotting_policies_scope_client",
                table: "slotting_policies",
                sql: "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_putaway_strategy_rules_item_category_id",
                table: "putaway_strategy_rules",
                column: "item_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_putaway_strategy_rules_preferred_zone_id",
                table: "putaway_strategy_rules",
                column: "preferred_zone_id");

            migrationBuilder.CreateIndex(
                name: "ux_putaway_rules_client_override_seq",
                table: "putaway_strategy_rules",
                columns: new[] { "facility_id", "client_id", "sequence" },
                unique: false,
                filter: "client_id IS NOT NULL AND is_deleted = FALSE AND is_active = TRUE");

            migrationBuilder.CreateIndex(
                name: "ux_putaway_rules_facility_default_seq",
                table: "putaway_strategy_rules",
                columns: new[] { "facility_id", "sequence" },
                unique: false,
                filter: "client_id IS NULL AND is_deleted = FALSE AND is_active = TRUE");

            migrationBuilder.Sql(@"
UPDATE slotting_policies
SET policy_scope = CASE WHEN client_id IS NULL THEN 'FacilityDefault' ELSE 'ClientOverride' END;

UPDATE product_affinity_policies
SET policy_scope = CASE WHEN client_id IS NULL THEN 'FacilityDefault' ELSE 'ClientOverride' END;

UPDATE putaway_strategy_rules
SET policy_scope = CASE WHEN client_id IS NULL THEN 'FacilityDefault' ELSE 'ClientOverride' END,
    effective_from_utc = CASE WHEN effective_from_utc < TIMESTAMPTZ '1900-01-01T00:00:00Z' THEN COALESCE(created_at, NOW()) ELSE effective_from_utc END;

UPDATE allocation_policies
SET policy_scope = CASE WHEN client_id IS NULL THEN 'FacilityDefault' ELSE 'ClientOverride' END,
    effective_from_utc = CASE WHEN effective_from_utc < TIMESTAMPTZ '1900-01-01T00:00:00Z' THEN COALESCE(created_at, NOW()) ELSE effective_from_utc END;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_putaway_strategy_rules_effective_dates",
                table: "putaway_strategy_rules",
                sql: "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");

            migrationBuilder.AddCheckConstraint(
                name: "ck_putaway_strategy_rules_scope_client",
                table: "putaway_strategy_rules",
                sql: "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_putaway_strategy_rules_sequence_pos",
                table: "putaway_strategy_rules",
                sql: "sequence >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_product_affinity_policies_scope_client",
                table: "product_affinity_policies",
                sql: "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_allocation_policies_client_id",
                table: "allocation_policies",
                column: "client_id");

            migrationBuilder.Sql(@"
CREATE UNIQUE INDEX ux_allocation_policies_scope_active
    ON allocation_policies (facility_id, client_id, item_category_id)
    NULLS NOT DISTINCT
    WHERE is_active = TRUE;");

            migrationBuilder.AddCheckConstraint(
                name: "ck_allocation_policies_effective_dates",
                table: "allocation_policies",
                sql: "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");

            migrationBuilder.AddCheckConstraint(
                name: "ck_allocation_policies_scope_client",
                table: "allocation_policies",
                sql: "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_picking_policies_client_id",
                table: "picking_policies",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_picking_policies_item_category_id",
                table: "picking_policies",
                column: "item_category_id");

            migrationBuilder.Sql(@"
CREATE UNIQUE INDEX ux_picking_policies_scope_active
    ON picking_policies (facility_id, client_id, item_category_id)
    NULLS NOT DISTINCT
    WHERE is_deleted = FALSE AND is_active = TRUE;");

            migrationBuilder.AddForeignKey(
                name: "fk_putaway_strategy_rules_item_categories_item_category_id",
                table: "putaway_strategy_rules",
                column: "item_category_id",
                principalTable: "item_categories",
                principalColumn: "category_id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_putaway_strategy_rules_warehouse_zones_preferred_zone_id",
                table: "putaway_strategy_rules",
                column: "preferred_zone_id",
                principalTable: "warehouse_zones",
                principalColumn: "zone_id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_putaway_strategy_rules_item_categories_item_category_id",
                table: "putaway_strategy_rules");

            migrationBuilder.DropForeignKey(
                name: "fk_putaway_strategy_rules_warehouse_zones_preferred_zone_id",
                table: "putaway_strategy_rules");

            migrationBuilder.DropTable(
                name: "picking_policies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_slotting_policies_scope_client",
                table: "slotting_policies");

            migrationBuilder.DropIndex(
                name: "ix_putaway_strategy_rules_item_category_id",
                table: "putaway_strategy_rules");

            migrationBuilder.DropIndex(
                name: "ix_putaway_strategy_rules_preferred_zone_id",
                table: "putaway_strategy_rules");

            migrationBuilder.DropIndex(
                name: "ux_putaway_rules_client_override_seq",
                table: "putaway_strategy_rules");

            migrationBuilder.DropIndex(
                name: "ux_putaway_rules_facility_default_seq",
                table: "putaway_strategy_rules");

            migrationBuilder.DropCheckConstraint(
                name: "ck_putaway_strategy_rules_effective_dates",
                table: "putaway_strategy_rules");

            migrationBuilder.DropCheckConstraint(
                name: "ck_putaway_strategy_rules_scope_client",
                table: "putaway_strategy_rules");

            migrationBuilder.DropCheckConstraint(
                name: "ck_putaway_strategy_rules_sequence_pos",
                table: "putaway_strategy_rules");

            migrationBuilder.DropCheckConstraint(
                name: "ck_product_affinity_policies_scope_client",
                table: "product_affinity_policies");

            migrationBuilder.DropIndex(
                name: "ix_allocation_policies_client_id",
                table: "allocation_policies");

            migrationBuilder.DropIndex(
                name: "ux_allocation_policies_scope_active",
                table: "allocation_policies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_allocation_policies_effective_dates",
                table: "allocation_policies");

            migrationBuilder.DropCheckConstraint(
                name: "ck_allocation_policies_scope_client",
                table: "allocation_policies");

            migrationBuilder.DropColumn(
                name: "allowed_hazard_classes_csv",
                table: "warehouse_zones");

            migrationBuilder.DropColumn(
                name: "is_hazmat_approved",
                table: "warehouse_zones");

            migrationBuilder.DropColumn(
                name: "policy_scope",
                table: "slotting_policies");

            migrationBuilder.DropColumn(
                name: "config_revision",
                table: "putaway_strategy_rules");

            migrationBuilder.DropColumn(
                name: "effective_from_utc",
                table: "putaway_strategy_rules");

            migrationBuilder.DropColumn(
                name: "effective_to_utc",
                table: "putaway_strategy_rules");

            migrationBuilder.DropColumn(
                name: "item_category_id",
                table: "putaway_strategy_rules");

            migrationBuilder.DropColumn(
                name: "policy_scope",
                table: "putaway_strategy_rules");

            migrationBuilder.DropColumn(
                name: "preferred_location_type",
                table: "putaway_strategy_rules");

            migrationBuilder.DropColumn(
                name: "preferred_zone_id",
                table: "putaway_strategy_rules");

            migrationBuilder.DropColumn(
                name: "policy_scope",
                table: "product_affinity_policies");

            migrationBuilder.DropColumn(
                name: "allowed_hazard_classes_csv",
                table: "location_storage_profiles");

            migrationBuilder.DropColumn(
                name: "is_hazmat_approved",
                table: "location_storage_profiles");

            migrationBuilder.DropColumn(
                name: "config_revision",
                table: "allocation_policies");

            migrationBuilder.DropColumn(
                name: "effective_from_utc",
                table: "allocation_policies");

            migrationBuilder.DropColumn(
                name: "effective_to_utc",
                table: "allocation_policies");

            migrationBuilder.DropColumn(
                name: "policy_scope",
                table: "allocation_policies");

            migrationBuilder.DropColumn(
                name: "priority",
                table: "allocation_policies");

            migrationBuilder.AlterColumn<Guid>(
                name: "client_id",
                table: "putaway_strategy_rules",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "client_id",
                table: "allocation_policies",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_putaway_strategy_rules_facility_id_sequence",
                table: "putaway_strategy_rules",
                columns: new[] { "facility_id", "sequence" });

            migrationBuilder.CreateIndex(
                name: "ix_allocation_policies_client_id_facility_id_item_category_id",
                table: "allocation_policies",
                columns: new[] { "client_id", "facility_id", "item_category_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_allocation_policies_facility_id",
                table: "allocation_policies",
                column: "facility_id");
        }
    }
}
