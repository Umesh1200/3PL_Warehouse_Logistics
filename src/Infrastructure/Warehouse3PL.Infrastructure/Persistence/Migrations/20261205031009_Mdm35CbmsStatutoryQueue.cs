using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Mdm35CbmsStatutoryQueue : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cbms_statutory_queue_entries",
                columns: table => new
                {
                    queue_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    legal_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    document_id = table.Column<Guid>(type: "uuid", nullable: false),
                    document_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    fiscal_year_label = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    seller_pan_snapshot = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    iro_software_permit_ref_snapshot = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    buyer_name_snapshot = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    buyer_tax_number_snapshot = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    subtotal_amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    tax_amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    total_amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    payload_hash_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    canonical_payload_json = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    status_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    queued_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    queued_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_transition_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_transition_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cbms_statutory_queue_entries", x => x.queue_entry_id);
                    table.ForeignKey(
                        name: "fk_cbms_statutory_queue_entries_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cbms_statutory_queue_audit_logs",
                columns: table => new
                {
                    audit_log_id = table.Column<Guid>(type: "uuid", nullable: false),
                    queue_entry_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    to_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cbms_statutory_queue_audit_logs", x => x.audit_log_id);
                    table.ForeignKey(
                        name: "fk_cbms_statutory_queue_audit_logs_cbms_statutory_queue_entrie",
                        column: x => x.queue_entry_id,
                        principalTable: "cbms_statutory_queue_entries",
                        principalColumn: "queue_entry_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_cbms_queue_audit_logs_entry_time",
                table: "cbms_statutory_queue_audit_logs",
                columns: new[] { "queue_entry_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_cbms_queue_entries_client_fac_status",
                table: "cbms_statutory_queue_entries",
                columns: new[] { "client_id", "facility_id", "status", "queued_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_cbms_queue_entries_doc_unique",
                table: "cbms_statutory_queue_entries",
                columns: new[] { "document_type", "document_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "cbms_statutory_queue_audit_logs");

            migrationBuilder.DropTable(
                name: "cbms_statutory_queue_entries");
        }
    }
}
