using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM5_1_C01_VaultCleanupObligations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "operation_id",
                table: "vaulted_credentials",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "vault_secret_cleanup_obligations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    integration_connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vaulted_credential_id = table.Column<Guid>(type: "uuid", nullable: true),
                    opaque_secret_reference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_vault_secret_cleanup_obligations", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_vaulted_credentials_operation_id",
                table: "vaulted_credentials",
                column: "operation_id");

            migrationBuilder.CreateIndex(
                name: "ix_vault_cleanup_status_next_attempt",
                table: "vault_secret_cleanup_obligations",
                columns: new[] { "status", "next_attempt_at_utc" });

            migrationBuilder.CreateIndex(
                name: "uq_vault_cleanup_ref_operation",
                table: "vault_secret_cleanup_obligations",
                columns: new[] { "opaque_secret_reference", "operation_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "vault_secret_cleanup_obligations");

            migrationBuilder.DropIndex(
                name: "ix_vaulted_credentials_operation_id",
                table: "vaulted_credentials");

            migrationBuilder.DropColumn(
                name: "operation_id",
                table: "vaulted_credentials");
        }
    }
}
