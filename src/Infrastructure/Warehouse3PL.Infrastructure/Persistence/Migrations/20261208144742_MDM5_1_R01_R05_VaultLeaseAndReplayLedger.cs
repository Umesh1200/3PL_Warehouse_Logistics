using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM5_1_R01_R05_VaultLeaseAndReplayLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_integration_connections_code_env_scope",
                table: "integration_connections");

            migrationBuilder.AddColumn<Guid>(
                name: "lease_fencing_token",
                table: "integration_outbox_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "integration_outbox_replay_ledgers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    outbox_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    integration_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    replay_idempotency_key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    replay_sequence_number = table.Column<int>(type: "integer", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    recorded_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_outbox_replay_ledgers", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_outbox_replay_ledgers_integration_outbox_events",
                        column: x => x.outbox_event_id,
                        principalTable: "integration_outbox_events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vaulted_credentials_integration_connection_id_credential_na",
                table: "vaulted_credentials",
                columns: new[] { "integration_connection_id", "credential_name" },
                unique: true,
                filter: "is_deleted = false AND slot = 'Primary' AND status = 'Active'");

            migrationBuilder.CreateIndex(
                name: "ix_vaulted_credentials_integration_connection_id_credential_na1",
                table: "vaulted_credentials",
                columns: new[] { "integration_connection_id", "credential_name" },
                unique: true,
                filter: "is_deleted = false AND slot = 'Secondary' AND status = 'RotatingOverlap'");

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_client_status",
                table: "integration_outbox_events",
                columns: new[] { "client_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_conn_created",
                table: "integration_outbox_events",
                columns: new[] { "integration_connection_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_facility_status",
                table: "integration_outbox_events",
                columns: new[] { "facility_id", "status" });

            migrationBuilder.CreateIndex(
                name: "uq_integration_outbox_event_key",
                table: "integration_outbox_events",
                column: "event_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_integration_connections_code_env_scope",
                table: "integration_connections",
                columns: new[] { "connection_code", "environment", "country_code", "facility_id", "client_id" },
                unique: true,
                filter: "is_deleted = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "uq_integration_outbox_replay_ledger_event_key",
                table: "integration_outbox_replay_ledgers",
                columns: new[] { "outbox_event_id", "replay_idempotency_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "integration_outbox_replay_ledgers");

            migrationBuilder.DropIndex(
                name: "ix_vaulted_credentials_integration_connection_id_credential_na",
                table: "vaulted_credentials");

            migrationBuilder.DropIndex(
                name: "ix_vaulted_credentials_integration_connection_id_credential_na1",
                table: "vaulted_credentials");

            migrationBuilder.DropIndex(
                name: "ix_integration_outbox_client_status",
                table: "integration_outbox_events");

            migrationBuilder.DropIndex(
                name: "ix_integration_outbox_conn_created",
                table: "integration_outbox_events");

            migrationBuilder.DropIndex(
                name: "ix_integration_outbox_facility_status",
                table: "integration_outbox_events");

            migrationBuilder.DropIndex(
                name: "uq_integration_outbox_event_key",
                table: "integration_outbox_events");

            migrationBuilder.DropIndex(
                name: "uq_integration_connections_code_env_scope",
                table: "integration_connections");

            migrationBuilder.DropColumn(
                name: "lease_fencing_token",
                table: "integration_outbox_events");

            migrationBuilder.CreateIndex(
                name: "uq_integration_connections_code_env_scope",
                table: "integration_connections",
                columns: new[] { "connection_code", "environment", "facility_id", "client_id" },
                unique: true,
                filter: "is_deleted = false")
                .Annotation("Npgsql:NullsDistinct", false);
        }
    }
}
