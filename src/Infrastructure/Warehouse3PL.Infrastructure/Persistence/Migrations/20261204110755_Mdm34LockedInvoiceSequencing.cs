using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Mdm34LockedInvoiceSequencing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "country_code",
                table: "invoice_sequences",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fiscal_year_label",
                table: "invoice_sequences",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "legal_entity_id",
                table: "invoice_sequences",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "idempotency_key",
                table: "customer_payments",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_payments_client_idempotency",
                table: "customer_payments",
                columns: new[] { "client_id", "idempotency_key" },
                unique: true,
                filter: "idempotency_key IS NOT NULL");

            migrationBuilder.Sql(
                "UPDATE invoice_sequences SET fiscal_year_label = CAST(fiscal_year AS character varying(16)) WHERE fiscal_year_label IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_customer_payments_client_idempotency",
                table: "customer_payments");

            migrationBuilder.DropColumn(
                name: "country_code",
                table: "invoice_sequences");

            migrationBuilder.DropColumn(
                name: "fiscal_year_label",
                table: "invoice_sequences");

            migrationBuilder.DropColumn(
                name: "legal_entity_id",
                table: "invoice_sequences");

            migrationBuilder.DropColumn(
                name: "idempotency_key",
                table: "customer_payments");
        }
    }
}
