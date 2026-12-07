using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM4_2_FleetIndexAndConcurrencyHardening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_vehicle_fleets_code_facility_unique",
                table: "vehicle_fleets");

            migrationBuilder.DropIndex(
                name: "ix_driver_profiles_code_facility_unique",
                table: "driver_profiles");

            migrationBuilder.DropIndex(
                name: "ix_dispatch_policies_scope_unique",
                table: "dispatch_policies");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_fleets_code_facility_unique",
                table: "vehicle_fleets",
                columns: new[] { "vehicle_code", "facility_id" },
                unique: true,
                filter: "is_deleted = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_driver_profiles_code_facility_unique",
                table: "driver_profiles",
                columns: new[] { "driver_code", "facility_id" },
                unique: true,
                filter: "is_deleted = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_dispatch_policies_scope_unique",
                table: "dispatch_policies",
                columns: new[] { "policy_code", "country_code", "facility_id", "client_id", "carrier_master_id", "version" },
                unique: true,
                filter: "is_deleted = false")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_vehicle_fleets_code_facility_unique",
                table: "vehicle_fleets");

            migrationBuilder.DropIndex(
                name: "ix_driver_profiles_code_facility_unique",
                table: "driver_profiles");

            migrationBuilder.DropIndex(
                name: "ix_dispatch_policies_scope_unique",
                table: "dispatch_policies");

            migrationBuilder.CreateIndex(
                name: "ix_vehicle_fleets_code_facility_unique",
                table: "vehicle_fleets",
                columns: new[] { "vehicle_code", "facility_id" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_driver_profiles_code_facility_unique",
                table: "driver_profiles",
                columns: new[] { "driver_code", "facility_id" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_dispatch_policies_scope_unique",
                table: "dispatch_policies",
                columns: new[] { "policy_code", "country_code", "facility_id", "client_id", "carrier_master_id", "version" },
                unique: true,
                filter: "is_deleted = false");
        }
    }
}
