using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Mdm35C02NullableUnresolvedAmounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "tax_amount",
                table: "cbms_statutory_queue_entries",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldPrecision: 18,
                oldScale: 4);

            migrationBuilder.AlterColumn<decimal>(
                name: "subtotal_amount",
                table: "cbms_statutory_queue_entries",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldPrecision: 18,
                oldScale: 4);

            migrationBuilder.AddColumn<bool>(
                name: "is_tax_breakdown_resolved",
                table: "cbms_statutory_queue_entries",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "tax_breakdown_status",
                table: "cbms_statutory_queue_entries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "RESOLVED");

            // C02: Reconcile existing queue records from reliable immutable canonical payload evidence
            // without fabricating historical tax values or rewriting canonical_payload_json.
            migrationBuilder.Sql(@"
                UPDATE cbms_statutory_queue_entries
                SET subtotal_amount = NULL,
                    tax_amount = NULL,
                    is_tax_breakdown_resolved = FALSE,
                    tax_breakdown_status = 'UNRESOLVED'
                WHERE canonical_payload_json LIKE '%""taxBreakdownStatus"":""UNRESOLVED""%';

                UPDATE cbms_statutory_queue_entries
                SET tax_breakdown_status = 'RESOLVED_INVOICE'
                WHERE canonical_payload_json LIKE '%""taxBreakdownStatus"":""RESOLVED_INVOICE""%';

                UPDATE cbms_statutory_queue_entries
                SET tax_breakdown_status = 'RESOLVED_ZERO_TAX'
                WHERE canonical_payload_json LIKE '%""taxBreakdownStatus"":""RESOLVED_ZERO_TAX""%';

                UPDATE cbms_statutory_queue_entries
                SET tax_breakdown_status = 'RESOLVED_FULL_INVOICE_REVERSAL'
                WHERE canonical_payload_json LIKE '%""taxBreakdownStatus"":""RESOLVED_FULL_INVOICE_REVERSAL""%';
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_tax_breakdown_resolved",
                table: "cbms_statutory_queue_entries");

            migrationBuilder.DropColumn(
                name: "tax_breakdown_status",
                table: "cbms_statutory_queue_entries");

            migrationBuilder.AlterColumn<decimal>(
                name: "tax_amount",
                table: "cbms_statutory_queue_entries",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldPrecision: 18,
                oldScale: 4,
                oldNullable: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "subtotal_amount",
                table: "cbms_statutory_queue_entries",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldPrecision: 18,
                oldScale: 4,
                oldNullable: true);
        }
    }
}
