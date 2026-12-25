using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Mdm32C01SnapshotProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "buyer_address_snapshot",
                table: "invoices",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "buyer_legal_name_snapshot",
                table: "invoices",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "fx_rate_record_id",
                table: "invoices",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fx_source_authority",
                table: "invoices",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_legacy_pre_mdm32",
                table: "invoices",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "seller_address_snapshot",
                table: "invoices",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.Sql("UPDATE invoices SET is_legacy_pre_mdm32 = TRUE WHERE snapshot_captured_at_utc IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "buyer_address_snapshot",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "buyer_legal_name_snapshot",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "fx_rate_record_id",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "fx_source_authority",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "is_legacy_pre_mdm32",
                table: "invoices");

            migrationBuilder.DropColumn(
                name: "seller_address_snapshot",
                table: "invoices");
        }
    }
}
