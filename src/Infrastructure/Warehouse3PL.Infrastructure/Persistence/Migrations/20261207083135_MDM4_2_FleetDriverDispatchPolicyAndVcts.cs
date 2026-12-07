using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM4_2_FleetDriverDispatchPolicyAndVcts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "dispatch_policy_code",
                table: "shipments",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "dispatch_policy_id",
                table: "shipments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "driver_profile_id",
                table: "shipments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vcts_readiness_notes",
                table: "shipments",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vcts_readiness_status",
                table: "shipments",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "vcts_reference_code",
                table: "shipments",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "vehicle_fleet_id",
                table: "shipments",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "dispatch_policies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    carrier_master_id = table.Column<Guid>(type: "uuid", nullable: true),
                    require_driver_profile = table.Column<bool>(type: "boolean", nullable: false),
                    require_vehicle_assignment = table.Column<bool>(type: "boolean", nullable: false),
                    enforce_vehicle_capacity = table.Column<bool>(type: "boolean", nullable: false),
                    require_bill_of_lading_before_dispatch = table.Column<bool>(type: "boolean", nullable: false),
                    require_custody_acknowledgment = table.Column<bool>(type: "boolean", nullable: false),
                    enable_conditional_vcts = table.Column<bool>(type: "boolean", nullable: false),
                    block_dispatch_on_missing_vcts_data = table.Column<bool>(type: "boolean", nullable: false),
                    vcts_consignment_threshold_amount = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    effective_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    effective_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    config_revision = table.Column<long>(type: "bigint", nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_dispatch_policies", x => x.id);
                    table.ForeignKey(
                        name: "fk_dispatch_policies_carrier_masters_carrier_master_id",
                        column: x => x.carrier_master_id,
                        principalTable: "carrier_masters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_dispatch_policies_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_dispatch_policies_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "driver_profiles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    driver_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    full_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    phone_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    email = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    license_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    license_country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    license_expiry_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    national_id_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    carrier_master_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    config_revision = table.Column<long>(type: "bigint", nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_driver_profiles", x => x.id);
                    table.ForeignKey(
                        name: "fk_driver_profiles_carrier_masters_carrier_master_id",
                        column: x => x.carrier_master_id,
                        principalTable: "carrier_masters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_driver_profiles_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_driver_profiles_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_driver_profiles_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "vehicle_fleets",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    vehicle_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    registration_number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    vehicle_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    make_model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    carrier_master_id = table.Column<Guid>(type: "uuid", nullable: true),
                    default_driver_profile_id = table.Column<Guid>(type: "uuid", nullable: true),
                    max_weight_capacity_kg = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: false),
                    max_volume_capacity_cm3 = table.Column<decimal>(type: "numeric(14,3)", precision: 14, scale: 3, nullable: false),
                    max_package_count = table.Column<int>(type: "integer", nullable: true),
                    registration_expiry_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    insurance_expiry_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    config_revision = table.Column<long>(type: "bigint", nullable: false),
                    notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("pk_vehicle_fleets", x => x.id);
                    table.ForeignKey(
                        name: "fk_vehicle_fleets_carrier_masters_carrier_master_id",
                        column: x => x.carrier_master_id,
                        principalTable: "carrier_masters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_vehicle_fleets_driver_profiles_default_driver_profile_id",
                        column: x => x.default_driver_profile_id,
                        principalTable: "driver_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_vehicle_fleets_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_shipments_dispatch_policy_id",
                table: "shipments",
                column: "dispatch_policy_id");

            migrationBuilder.CreateIndex(
                name: "ix_shipments_driver_profile_id",
                table: "shipments",
                column: "driver_profile_id");

            migrationBuilder.CreateIndex(
                name: "ix_shipments_vehicle_fleet_id",
                table: "shipments",
                column: "vehicle_fleet_id");

            migrationBuilder.CreateIndex(
                name: "ix_dispatch_policies_active_scope",
                table: "dispatch_policies",
                columns: new[] { "is_active", "status", "country_code", "facility_id" });

            migrationBuilder.CreateIndex(
                name: "ix_dispatch_policies_carrier_master_id",
                table: "dispatch_policies",
                column: "carrier_master_id");

            migrationBuilder.CreateIndex(
                name: "ix_dispatch_policies_client_id",
                table: "dispatch_policies",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_dispatch_policies_facility_id",
                table: "dispatch_policies",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_dispatch_policies_scope_unique",
                table: "dispatch_policies",
                columns: new[] { "policy_code", "country_code", "facility_id", "client_id", "carrier_master_id", "version" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_driver_profiles_carrier_master_id",
                table: "driver_profiles",
                column: "carrier_master_id");

            migrationBuilder.CreateIndex(
                name: "ix_driver_profiles_client_id",
                table: "driver_profiles",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_driver_profiles_code_facility_unique",
                table: "driver_profiles",
                columns: new[] { "driver_code", "facility_id" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_driver_profiles_facility_active",
                table: "driver_profiles",
                columns: new[] { "facility_id", "is_active", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_driver_profiles_user_unique",
                table: "driver_profiles",
                column: "user_id",
                unique: true,
                filter: "user_id IS NOT NULL AND is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_fleets_carrier_master_id",
                table: "vehicle_fleets",
                column: "carrier_master_id");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_fleets_code_facility_unique",
                table: "vehicle_fleets",
                columns: new[] { "vehicle_code", "facility_id" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_fleets_default_driver_profile_id",
                table: "vehicle_fleets",
                column: "default_driver_profile_id");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_fleets_facility_active",
                table: "vehicle_fleets",
                columns: new[] { "facility_id", "is_active", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_fleets_registration_unique",
                table: "vehicle_fleets",
                column: "registration_number",
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.AddForeignKey(
                name: "fk_shipments_dispatch_policies_dispatch_policy_id",
                table: "shipments",
                column: "dispatch_policy_id",
                principalTable: "dispatch_policies",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_shipments_driver_profiles_driver_profile_id",
                table: "shipments",
                column: "driver_profile_id",
                principalTable: "driver_profiles",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_shipments_vehicle_fleets_vehicle_fleet_id",
                table: "shipments",
                column: "vehicle_fleet_id",
                principalTable: "vehicle_fleets",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_shipments_dispatch_policies_dispatch_policy_id",
                table: "shipments");

            migrationBuilder.DropForeignKey(
                name: "fk_shipments_driver_profiles_driver_profile_id",
                table: "shipments");

            migrationBuilder.DropForeignKey(
                name: "fk_shipments_vehicle_fleets_vehicle_fleet_id",
                table: "shipments");

            migrationBuilder.DropTable(
                name: "dispatch_policies");

            migrationBuilder.DropTable(
                name: "vehicle_fleets");

            migrationBuilder.DropTable(
                name: "driver_profiles");

            migrationBuilder.DropIndex(
                name: "ix_shipments_dispatch_policy_id",
                table: "shipments");

            migrationBuilder.DropIndex(
                name: "ix_shipments_driver_profile_id",
                table: "shipments");

            migrationBuilder.DropIndex(
                name: "ix_shipments_vehicle_fleet_id",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "dispatch_policy_code",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "dispatch_policy_id",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "driver_profile_id",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "vcts_readiness_notes",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "vcts_readiness_status",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "vcts_reference_code",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "vehicle_fleet_id",
                table: "shipments");
        }
    }
}
