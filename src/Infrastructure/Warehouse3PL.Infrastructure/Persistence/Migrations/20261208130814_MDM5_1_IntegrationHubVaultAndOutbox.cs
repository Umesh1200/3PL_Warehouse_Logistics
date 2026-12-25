using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM5_1_IntegrationHubVaultAndOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "integration_connections",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    connection_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    provider_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    environment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    auth_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    country_code = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    base_endpoint_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    capabilities_json = table.Column<string>(type: "text", nullable: true),
                    configuration_json = table.Column<string>(type: "text", nullable: true),
                    timeout_seconds = table.Column<int>(type: "integer", nullable: false),
                    max_retry_attempts = table.Column<int>(type: "integer", nullable: false),
                    base_backoff_seconds = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    config_revision = table.Column<int>(type: "integer", nullable: false),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("pk_integration_connections", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_connections_clients_client_id",
                        column: x => x.client_id,
                        principalTable: "clients",
                        principalColumn: "client_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_integration_connections_facilities_facility_id",
                        column: x => x.facility_id,
                        principalTable: "facilities",
                        principalColumn: "facility_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "secret_access_audit_logs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    vaulted_credential_id = table.Column<Guid>(type: "uuid", nullable: true),
                    integration_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    secret_version = table.Column<int>(type: "integer", nullable: true),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    actor_user_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    outcome = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    details = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_secret_access_audit_logs", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "external_code_mappings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    integration_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    @namespace = table.Column<string>(name: "namespace", type: "character varying(40)", maxLength: 40, nullable: false),
                    internal_entity_type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    internal_code = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    external_code = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    direction = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    effective_from_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    effective_to_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    status = table.Column<string>(type: "character varying(25)", maxLength: 25, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    config_revision = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_external_code_mappings", x => x.id);
                    table.ForeignKey(
                        name: "fk_external_code_mappings_integration_connections_integration_",
                        column: x => x.integration_connection_id,
                        principalTable: "integration_connections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_outbox_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    integration_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: true),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: true),
                    event_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    event_type = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    payload_version = table.Column<int>(type: "integer", nullable: false),
                    payload_json = table.Column<string>(type: "text", nullable: false),
                    payload_hash_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    max_attempts = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    lease_owner = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    lease_expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    last_error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    processed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    dead_lettered_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    replay_count = table.Column<int>(type: "integer", nullable: false),
                    last_replay_idempotency_key = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    config_revision = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_outbox_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_outbox_events_integration_connections_integrati",
                        column: x => x.integration_connection_id,
                        principalTable: "integration_connections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "vaulted_credentials",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    integration_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    credential_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    slot = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    secret_version = table.Column<int>(type: "integer", nullable: false),
                    vault_provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    opaque_secret_reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    masked_preview = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    activated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    overlap_expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    expires_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revoked_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    revocation_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    config_revision = table.Column<int>(type: "integer", nullable: false),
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
                    table.PrimaryKey("pk_vaulted_credentials", x => x.id);
                    table.ForeignKey(
                        name: "fk_vaulted_credentials_integration_connections_integration_con",
                        column: x => x.integration_connection_id,
                        principalTable: "integration_connections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "integration_outbox_audit_logs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    outbox_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    integration_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    attempt_number = table.Column<int>(type: "integer", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    worker_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    details = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_integration_outbox_audit_logs", x => x.id);
                    table.ForeignKey(
                        name: "fk_integration_outbox_audit_logs_integration_outbox_events_out",
                        column: x => x.outbox_event_id,
                        principalTable: "integration_outbox_events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_external_code_mappings_inbound",
                table: "external_code_mappings",
                columns: new[] { "integration_connection_id", "namespace", "external_code", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_external_code_mappings_outbound",
                table: "external_code_mappings",
                columns: new[] { "integration_connection_id", "namespace", "internal_code", "status" });

            migrationBuilder.CreateIndex(
                name: "uq_external_code_mappings_active_tuple",
                table: "external_code_mappings",
                columns: new[] { "integration_connection_id", "namespace", "internal_code", "external_code", "direction" },
                unique: true,
                filter: "is_deleted = false AND is_active = true");

            migrationBuilder.CreateIndex(
                name: "ix_integration_connections_client_id",
                table: "integration_connections",
                column: "client_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_connections_facility_id",
                table: "integration_connections",
                column: "facility_id");

            migrationBuilder.CreateIndex(
                name: "ix_integration_connections_lookup",
                table: "integration_connections",
                columns: new[] { "category", "environment", "status", "facility_id", "client_id" });

            migrationBuilder.CreateIndex(
                name: "uq_integration_connections_code_env_scope",
                table: "integration_connections",
                columns: new[] { "connection_code", "environment", "facility_id", "client_id" },
                unique: true,
                filter: "is_deleted = false")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_audit_event_time",
                table: "integration_outbox_audit_logs",
                columns: new[] { "outbox_event_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_status_lease",
                table: "integration_outbox_events",
                columns: new[] { "status", "lease_expires_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_integration_outbox_status_next_attempt",
                table: "integration_outbox_events",
                columns: new[] { "status", "next_attempt_at_utc" });

            migrationBuilder.CreateIndex(
                name: "uq_integration_outbox_conn_idempotency",
                table: "integration_outbox_events",
                columns: new[] { "integration_connection_id", "idempotency_key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_secret_access_audit_conn_time",
                table: "secret_access_audit_logs",
                columns: new[] { "integration_connection_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_secret_access_audit_credential",
                table: "secret_access_audit_logs",
                column: "vaulted_credential_id");

            migrationBuilder.CreateIndex(
                name: "ix_vaulted_credentials_active_slot",
                table: "vaulted_credentials",
                columns: new[] { "integration_connection_id", "credential_name", "slot", "status" });

            migrationBuilder.CreateIndex(
                name: "uq_vaulted_credentials_conn_name_version",
                table: "vaulted_credentials",
                columns: new[] { "integration_connection_id", "credential_name", "secret_version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "external_code_mappings");

            migrationBuilder.DropTable(
                name: "integration_outbox_audit_logs");

            migrationBuilder.DropTable(
                name: "secret_access_audit_logs");

            migrationBuilder.DropTable(
                name: "vaulted_credentials");

            migrationBuilder.DropTable(
                name: "integration_outbox_events");

            migrationBuilder.DropTable(
                name: "integration_connections");
        }
    }
}
