using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase756_ImmutableAlertHistoryAndStableIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_monitoring_alerts_rule_id_evidence_key",
                table: "monitoring_alerts");

            migrationBuilder.AddColumn<DateTime>(
                name: "last_successful_evaluation_at_utc",
                table: "monitoring_rules",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_active_occurrence",
                table: "monitoring_alerts",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "observation_scope",
                table: "monitoring_alerts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "ClientFacility");

            migrationBuilder.AddColumn<int>(
                name: "occurrence_number",
                table: "monitoring_alerts",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "monitoring_alert_transitions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    alert_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurrence_number = table.Column<int>(type: "integer", nullable: false),
                    from_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    to_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    action = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    rule_version_snapshot = table.Column<int>(type: "integer", nullable: false),
                    threshold_snapshot = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                    observed_value_snapshot = table.Column<decimal>(type: "numeric(28,8)", precision: 28, scale: 8, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_monitoring_alert_transitions", x => x.id);
                    table.ForeignKey(
                        name: "fk_monitoring_alert_transitions_monitoring_alerts_alert_id",
                        column: x => x.alert_id,
                        principalTable: "monitoring_alerts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_monitoring_alerts_active_occurrence",
                table: "monitoring_alerts",
                columns: new[] { "rule_id", "evidence_key" },
                unique: true,
                filter: "is_active_occurrence = true");

            migrationBuilder.CreateIndex(
                name: "ix_monitoring_alerts_rule_id_evidence_key_occurrence_number",
                table: "monitoring_alerts",
                columns: new[] { "rule_id", "evidence_key", "occurrence_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_monitoring_alert_transitions_alert_id_occurred_at_utc",
                table: "monitoring_alert_transitions",
                columns: new[] { "alert_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_monitoring_alert_transitions_rule_id_occurred_at_utc",
                table: "monitoring_alert_transitions",
                columns: new[] { "rule_id", "occurred_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "monitoring_alert_transitions");

            migrationBuilder.DropIndex(
                name: "ix_monitoring_alerts_active_occurrence",
                table: "monitoring_alerts");

            migrationBuilder.DropIndex(
                name: "ix_monitoring_alerts_rule_id_evidence_key_occurrence_number",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "last_successful_evaluation_at_utc",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "is_active_occurrence",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "observation_scope",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "occurrence_number",
                table: "monitoring_alerts");

            migrationBuilder.CreateIndex(
                name: "ix_monitoring_alerts_rule_id_evidence_key",
                table: "monitoring_alerts",
                columns: new[] { "rule_id", "evidence_key" },
                unique: true);
        }
    }
}
