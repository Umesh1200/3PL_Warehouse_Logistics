using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM4_1_CarrierServiceZoneAndRateMasters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "carrier_master_id",
                table: "carrier_rate_agreements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "carrier_service_id",
                table: "carrier_rate_agreements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "shipping_zone_id",
                table: "carrier_rate_agreements",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "carrier_masters",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    carrier_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    integration_mode = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    default_currency_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    scac_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    account_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    tracking_url_template = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    supports_label_generation = table.Column<bool>(type: "boolean", nullable: false),
                    supports_rate_shopping = table.Column<bool>(type: "boolean", nullable: false),
                    supports_tracking_webhooks = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("pk_carrier_masters", x => x.id);
                    table.ForeignKey(
                        name: "fk_carrier_masters_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_carrier_masters_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "carrier_services",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    carrier_master_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    service_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    service_level = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    transit_days_min = table.Column<int>(type: "integer", nullable: false),
                    transit_days_max = table.Column<int>(type: "integer", nullable: false),
                    is_guaranteed = table.Column<bool>(type: "boolean", nullable: false),
                    max_package_weight_kg = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    max_package_length_cm = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    cutoff_time_local = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("pk_carrier_services", x => x.id);
                    table.ForeignKey(
                        name: "fk_carrier_services_carrier_masters_carrier_master_id",
                        column: x => x.carrier_master_id,
                        principalTable: "carrier_masters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "shipping_zones",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    zone_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    carrier_master_id = table.Column<Guid>(type: "uuid", nullable: true),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    origin_facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    zone_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    default_transit_days = table.Column<int>(type: "integer", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("pk_shipping_zones", x => x.id);
                    table.ForeignKey(
                        name: "fk_shipping_zones_carrier_masters_carrier_master_id",
                        column: x => x.carrier_master_id,
                        principalTable: "carrier_masters",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_shipping_zones_facilities_origin_facility_id",
                        column: x => x.origin_facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shipping_zone_rules",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    shipping_zone_id = table.Column<Guid>(type: "uuid", nullable: false),
                    destination_country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    destination_state_or_province = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    postal_code_prefix = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    postal_code_range_start = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    postal_code_range_end = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    destination_city = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    priority = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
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
                    table.PrimaryKey("pk_shipping_zone_rules", x => x.id);
                    table.ForeignKey(
                        name: "fk_shipping_zone_rules_shipping_zones_shipping_zone_id",
                        column: x => x.shipping_zone_id,
                        principalTable: "shipping_zones",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_carrier_rate_agreements_carrier_master_id",
                table: "carrier_rate_agreements",
                column: "carrier_master_id");

            migrationBuilder.CreateIndex(
                name: "ix_carrier_rate_agreements_carrier_service_id",
                table: "carrier_rate_agreements",
                column: "carrier_service_id");

            migrationBuilder.CreateIndex(
                name: "ix_carrier_rate_agreements_shipping_zone_id",
                table: "carrier_rate_agreements",
                column: "shipping_zone_id");

            migrationBuilder.CreateIndex(
                name: "ix_carrier_masters_active_country",
                table: "carrier_masters",
                columns: new[] { "is_active", "status", "country_code" });

            migrationBuilder.CreateIndex(
                name: "ix_carrier_masters_client_id",
                table: "carrier_masters",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_carrier_masters_facility_id",
                table: "carrier_masters",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_carrier_masters_scope_unique",
                table: "carrier_masters",
                columns: new[] { "carrier_code", "country_code", "facility_id", "client_id" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_carrier_services_master_code_unique",
                table: "carrier_services",
                columns: new[] { "carrier_master_id", "service_code" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_shipping_zone_rules_lookup",
                table: "shipping_zone_rules",
                columns: new[] { "shipping_zone_id", "destination_country_code", "is_active" });

            migrationBuilder.CreateIndex(
                name: "ix_shipping_zones_carrier_master_id",
                table: "shipping_zones",
                column: "carrier_master_id");

            migrationBuilder.CreateIndex(
                name: "ix_shipping_zones_origin_facility_id",
                table: "shipping_zones",
                column: "origin_facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_shipping_zones_scope_unique",
                table: "shipping_zones",
                columns: new[] { "zone_code", "country_code", "carrier_master_id", "origin_facility_id" },
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.AddForeignKey(
                name: "fk_carrier_rate_agreements_carrier_masters_carrier_master_id",
                table: "carrier_rate_agreements",
                column: "carrier_master_id",
                principalTable: "carrier_masters",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_carrier_rate_agreements_carrier_services_carrier_service_id",
                table: "carrier_rate_agreements",
                column: "carrier_service_id",
                principalTable: "carrier_services",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_carrier_rate_agreements_shipping_zones_shipping_zone_id",
                table: "carrier_rate_agreements",
                column: "shipping_zone_id",
                principalTable: "shipping_zones",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_carrier_rate_agreements_carrier_masters_carrier_master_id",
                table: "carrier_rate_agreements");

            migrationBuilder.DropForeignKey(
                name: "fk_carrier_rate_agreements_carrier_services_carrier_service_id",
                table: "carrier_rate_agreements");

            migrationBuilder.DropForeignKey(
                name: "fk_carrier_rate_agreements_shipping_zones_shipping_zone_id",
                table: "carrier_rate_agreements");

            migrationBuilder.DropTable(
                name: "carrier_services");

            migrationBuilder.DropTable(
                name: "shipping_zone_rules");

            migrationBuilder.DropTable(
                name: "shipping_zones");

            migrationBuilder.DropTable(
                name: "carrier_masters");

            migrationBuilder.DropIndex(
                name: "ix_carrier_rate_agreements_carrier_master_id",
                table: "carrier_rate_agreements");

            migrationBuilder.DropIndex(
                name: "ix_carrier_rate_agreements_carrier_service_id",
                table: "carrier_rate_agreements");

            migrationBuilder.DropIndex(
                name: "ix_carrier_rate_agreements_shipping_zone_id",
                table: "carrier_rate_agreements");

            migrationBuilder.DropColumn(
                name: "carrier_master_id",
                table: "carrier_rate_agreements");

            migrationBuilder.DropColumn(
                name: "carrier_service_id",
                table: "carrier_rate_agreements");

            migrationBuilder.DropColumn(
                name: "shipping_zone_id",
                table: "carrier_rate_agreements");
        }
    }
}
