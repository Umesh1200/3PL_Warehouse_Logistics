using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM3_1_FinancialAndTaxMasters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tax_jurisdictions",
                columns: table => new
                {
                    tax_jurisdiction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    jurisdiction_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    administrative_division_id = table.Column<Guid>(type: "uuid", nullable: true),
                    jurisdiction_level = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    tax_authority_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    default_currency_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    config_revision = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_jurisdictions", x => x.tax_jurisdiction_id);
                    table.ForeignKey(
                        name: "fk_tax_jurisdictions_administrative_divisions_administrative_d",
                        column: x => x.administrative_division_id,
                        principalTable: "administrative_divisions",
                        principalColumn: "division_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tax_jurisdictions_country_profiles_country_code",
                        column: x => x.country_code,
                        principalTable: "country_profiles",
                        principalColumn: "country_code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "client_tax_profiles",
                columns: table => new
                {
                    client_tax_profile_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_jurisdiction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    tax_identifier_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    tax_registration_number = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    exemption_status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    exemption_certificate_number = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    exemption_certificate_expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    effective_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    effective_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    is_default_for_jurisdiction = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    config_revision = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_client_tax_profiles", x => x.client_tax_profile_id);
                    table.CheckConstraint("ck_client_tax_profiles_effective_window", "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");
                    table.ForeignKey(
                        name: "fk_client_tax_profiles_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_client_tax_profiles_country_profiles_country_code",
                        column: x => x.country_code,
                        principalTable: "country_profiles",
                        principalColumn: "country_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_client_tax_profiles_tax_jurisdictions_tax_jurisdiction_id",
                        column: x => x.tax_jurisdiction_id,
                        principalTable: "tax_jurisdictions",
                        principalColumn: "tax_jurisdiction_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tax_rate_rules",
                columns: table => new
                {
                    tax_rate_rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_jurisdiction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: true),
                    rule_code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    rule_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    tax_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    exemption_treatment = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    calculation_basis = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    rate_percentage = table.Column<decimal>(type: "numeric(9,4)", precision: 9, scale: 4, nullable: false),
                    applicable_activity_category = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    effective_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    effective_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    statutory_reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    config_revision = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    is_deleted = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    deleted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tax_rate_rules", x => x.tax_rate_rule_id);
                    table.CheckConstraint("ck_tax_rate_rules_effective_window", "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");
                    table.CheckConstraint("ck_tax_rate_rules_exempt_zero_rate", "exemption_treatment NOT IN ('ZeroRated', 'Exempt') OR rate_percentage = 0");
                    table.CheckConstraint("ck_tax_rate_rules_rate_bounds", "rate_percentage >= 0 AND rate_percentage <= 100");
                    table.ForeignKey(
                        name: "fk_tax_rate_rules_legal_entities_legal_entity_id",
                        column: x => x.legal_entity_id,
                        principalTable: "legal_entities",
                        principalColumn: "legal_entity_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tax_rate_rules_tax_jurisdictions_tax_jurisdiction_id",
                        column: x => x.tax_jurisdiction_id,
                        principalTable: "tax_jurisdictions",
                        principalColumn: "tax_jurisdiction_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_client_tax_profiles_client_id_tax_jurisdiction_id_is_active",
                table: "client_tax_profiles",
                columns: new[] { "client_id", "tax_jurisdiction_id", "is_active", "effective_from_utc" },
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_client_tax_profiles_country_code",
                table: "client_tax_profiles",
                column: "country_code");

            migrationBuilder.CreateIndex(
                name: "ix_client_tax_profiles_tax_jurisdiction_id",
                table: "client_tax_profiles",
                column: "tax_jurisdiction_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_jurisdictions_administrative_division_id",
                table: "tax_jurisdictions",
                column: "administrative_division_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_jurisdictions_country_code_administrative_division_id_i",
                table: "tax_jurisdictions",
                columns: new[] { "country_code", "administrative_division_id", "is_active" },
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_tax_jurisdictions_jurisdiction_code",
                table: "tax_jurisdictions",
                column: "jurisdiction_code",
                unique: true,
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_tax_rate_rules_legal_entity_id",
                table: "tax_rate_rules",
                column: "legal_entity_id");

            migrationBuilder.CreateIndex(
                name: "ix_tax_rate_rules_tax_jurisdiction_id_legal_entity_id_tax_type",
                table: "tax_rate_rules",
                columns: new[] { "tax_jurisdiction_id", "legal_entity_id", "tax_type", "is_active", "effective_from_utc" },
                filter: "is_deleted = false");

            migrationBuilder.CreateIndex(
                name: "ix_tax_rate_rules_tax_jurisdiction_id_rule_code",
                table: "tax_rate_rules",
                columns: new[] { "tax_jurisdiction_id", "rule_code" },
                unique: true,
                filter: "is_deleted = false");

            if (ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");

                migrationBuilder.Sql(@"
ALTER TABLE tax_rate_rules
ADD CONSTRAINT ex_tax_rate_rules_active_no_overlap
EXCLUDE USING gist (
    tax_jurisdiction_id WITH =,
    COALESCE(legal_entity_id, '00000000-0000-0000-0000-000000000000'::uuid) WITH =,
    tax_type WITH =,
    COALESCE(applicable_activity_category, '') WITH =,
    tstzrange(effective_from_utc, COALESCE(effective_to_utc, 'infinity'::timestamptz), '[)') WITH &&
)
WHERE (is_active = true AND is_deleted = false);");

                migrationBuilder.Sql(@"
ALTER TABLE client_tax_profiles
ADD CONSTRAINT ex_client_tax_profiles_active_no_overlap
EXCLUDE USING gist (
    client_id WITH =,
    tax_jurisdiction_id WITH =,
    tstzrange(effective_from_utc, COALESCE(effective_to_utc, 'infinity'::timestamptz), '[)') WITH &&
)
WHERE (is_active = true AND is_deleted = false);");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "client_tax_profiles");

            migrationBuilder.DropTable(
                name: "tax_rate_rules");

            migrationBuilder.DropTable(
                name: "tax_jurisdictions");
        }
    }
}
