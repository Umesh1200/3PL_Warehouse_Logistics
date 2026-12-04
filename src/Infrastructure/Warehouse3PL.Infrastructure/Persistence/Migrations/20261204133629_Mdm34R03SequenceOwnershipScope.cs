using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Mdm34R03SequenceOwnershipScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_invoices_client_number",
                table: "invoices");

            migrationBuilder.DropIndex(
                name: "ix_invoice_sequences_client_year_prefix",
                table: "invoice_sequences");

            migrationBuilder.DropIndex(
                name: "ix_credit_notes_client_number",
                table: "credit_notes");

            migrationBuilder.AddColumn<Guid>(
                name: "legal_entity_id",
                table: "credit_notes",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql(@"
                UPDATE credit_notes cn
                SET legal_entity_id = i.legal_entity_id
                FROM invoices i
                WHERE cn.original_invoice_id = i.invoice_id
                  AND cn.legal_entity_id IS NULL
                  AND i.legal_entity_id IS NOT NULL;

                UPDATE invoice_sequences s
                SET country_code = le.country_code
                FROM legal_entities le
                WHERE s.legal_entity_id = le.legal_entity_id
                  AND s.country_code IS NULL
                  AND le.country_code IS NOT NULL;
            ");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_client_legal_entity_number",
                table: "invoices",
                columns: new[] { "client_id", "legal_entity_id", "invoice_number" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_invoice_sequences_scope",
                table: "invoice_sequences",
                columns: new[] { "client_id", "legal_entity_id", "country_code", "fiscal_year", "prefix" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_credit_notes_client_legal_entity_number",
                table: "credit_notes",
                columns: new[] { "client_id", "legal_entity_id", "credit_note_number" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_invoices_client_legal_entity_number",
                table: "invoices");

            migrationBuilder.DropIndex(
                name: "ix_invoice_sequences_scope",
                table: "invoice_sequences");

            migrationBuilder.DropIndex(
                name: "ix_credit_notes_client_legal_entity_number",
                table: "credit_notes");

            migrationBuilder.DropColumn(
                name: "legal_entity_id",
                table: "credit_notes");

            migrationBuilder.CreateIndex(
                name: "ix_invoices_client_number",
                table: "invoices",
                columns: new[] { "client_id", "invoice_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invoice_sequences_client_year_prefix",
                table: "invoice_sequences",
                columns: new[] { "client_id", "fiscal_year", "prefix" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_credit_notes_client_number",
                table: "credit_notes",
                columns: new[] { "client_id", "credit_note_number" },
                unique: true);
        }
    }
}
