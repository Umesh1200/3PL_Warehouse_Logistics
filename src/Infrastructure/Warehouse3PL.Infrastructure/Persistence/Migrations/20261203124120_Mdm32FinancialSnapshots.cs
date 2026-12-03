using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Mdm32FinancialSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "compliance_policy_code",
                table: "shipments",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "compliance_policy_id",
                table: "shipments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "compliance_policy_version",
                table: "shipments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "shipments",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_country_code",
                table: "shipments",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_legal_code",
                table: "shipments",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "issuing_legal_entity_id",
                table: "shipments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_legal_name",
                table: "shipments",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "legal_entity_config_revision",
                table: "shipments",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin_facility_country_code",
                table: "shipments",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "snapshot_captured_at_utc",
                table: "shipments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "client_tax_profile_config_revision",
                table: "outbound_order_lines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "client_tax_profile_id",
                table: "outbound_order_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_country_code",
                table: "outbound_order_lines",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_legal_code",
                table: "outbound_order_lines",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "issuing_legal_entity_id",
                table: "outbound_order_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "legal_entity_config_revision",
                table: "outbound_order_lines",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "snapshot_captured_at_utc",
                table: "outbound_order_lines",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_treatment_snapshot",
                table: "outbound_order_lines",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "transaction_currency_code",
                table: "outbound_order_lines",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "base_currency_total_amount",
                table: "invoices",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_exemption_certificate_number",
                table: "invoices",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_exemption_status",
                table: "invoices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_tax_identifier_type",
                table: "invoices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "buyer_tax_profile_config_revision",
                table: "invoices",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "buyer_tax_profile_id",
                table: "invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_tax_registration_number",
                table: "invoices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "config_scope_epoch_snapshot",
                table: "invoices",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "exchange_rate",
                table: "invoices",
                type: "numeric(18,8)",
                precision: 18,
                scale: 8,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "fx_effective_date_utc",
                table: "invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_cbms_mandated_snapshot",
                table: "invoices",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_financial_snapshot_locked",
                table: "invoices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "legal_entity_config_revision",
                table: "invoices",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "legal_entity_id",
                table: "invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reporting_currency_code",
                table: "invoices",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_country_code",
                table: "invoices",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_legal_code",
                table: "invoices",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_legal_name",
                table: "invoices",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_tax_identifier_type",
                table: "invoices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "seller_tax_registration_number",
                table: "invoices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "snapshot_captured_at_utc",
                table: "invoices",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_calculation_basis",
                table: "invoices",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_jurisdiction_code",
                table: "invoices",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "tax_jurisdiction_config_revision",
                table: "invoices",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tax_jurisdiction_id",
                table: "invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_rate_rule_code",
                table: "invoices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "tax_rate_rule_config_revision",
                table: "invoices",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "tax_rate_rule_id",
                table: "invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_tax_registration_number",
                table: "bills_of_lading",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "compliance_policy_code",
                table: "bills_of_lading",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "compliance_policy_id",
                table: "bills_of_lading",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "compliance_policy_version",
                table: "bills_of_lading",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "bills_of_lading",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_country_code",
                table: "bills_of_lading",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_legal_code",
                table: "bills_of_lading",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "issuing_legal_entity_id",
                table: "bills_of_lading",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_legal_name",
                table: "bills_of_lading",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "issuing_tax_registration_number",
                table: "bills_of_lading",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "legal_entity_config_revision",
                table: "bills_of_lading",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "snapshot_captured_at_utc",
                table: "bills_of_lading",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoices_tax_rate_rule_id",
                table: "invoices",
                column: "tax_rate_rule_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_invoices_tax_rate_rule_id",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "compliance_policy_code",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "compliance_policy_id",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "compliance_policy_version",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "issuing_country_code",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "issuing_legal_code",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "issuing_legal_entity_id",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "issuing_legal_name",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "legal_entity_config_revision",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "origin_facility_country_code",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "snapshot_captured_at_utc",
                table: "shipments");

            migrationBuilder.DropColumn(
                name: "client_tax_profile_config_revision",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "client_tax_profile_id",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "issuing_country_code",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "issuing_legal_code",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "issuing_legal_entity_id",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "legal_entity_config_revision",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "snapshot_captured_at_utc",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "tax_treatment_snapshot",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "transaction_currency_code",
                table: "outbound_order_lines");

            migrationBuilder.DropColumn(
                name: "base_currency_total_amount",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "buyer_exemption_certificate_number",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "buyer_exemption_status",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "buyer_tax_identifier_type",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "buyer_tax_profile_config_revision",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "buyer_tax_profile_id",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "buyer_tax_registration_number",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "config_scope_epoch_snapshot",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "exchange_rate",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "fx_effective_date_utc",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "is_cbms_mandated_snapshot",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "is_financial_snapshot_locked",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "legal_entity_config_revision",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "legal_entity_id",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "reporting_currency_code",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "seller_country_code",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "seller_legal_code",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "seller_legal_name",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "seller_tax_identifier_type",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "seller_tax_registration_number",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "snapshot_captured_at_utc",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "tax_calculation_basis",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "tax_jurisdiction_code",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "tax_jurisdiction_config_revision",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "tax_jurisdiction_id",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "tax_rate_rule_code",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "tax_rate_rule_config_revision",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "tax_rate_rule_id",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "buyer_tax_registration_number",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "compliance_policy_code",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "compliance_policy_id",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "compliance_policy_version",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "issuing_country_code",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "issuing_legal_code",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "issuing_legal_entity_id",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "issuing_legal_name",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "issuing_tax_registration_number",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "legal_entity_config_revision",
                table: "bills_of_lading");

            migrationBuilder.DropColumn(
                name: "snapshot_captured_at_utc",
                table: "bills_of_lading");
        }
    }
}
