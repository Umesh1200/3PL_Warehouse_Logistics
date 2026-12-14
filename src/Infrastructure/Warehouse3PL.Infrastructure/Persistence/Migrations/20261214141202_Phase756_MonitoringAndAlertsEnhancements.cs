using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase756_MonitoringAndAlertsEnhancements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "category",
                table: "monitoring_rules",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "Operational");

            migrationBuilder.AddColumn<int>(
                name: "cooldown_minutes",
                table: "monitoring_rules",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "effective_from_utc",
                table: "monitoring_rules",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "effective_to_utc",
                table: "monitoring_rules",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "evaluation_window_days",
                table: "monitoring_rules",
                type: "integer",
                nullable: false,
                defaultValue: 366);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_evaluated_at_utc",
                table: "monitoring_rules",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_evaluation_error",
                table: "monitoring_rules",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "last_evaluation_status",
                table: "monitoring_rules",
                type: "character varying(48)",
                maxLength: 48,
                nullable: false,
                defaultValue: "NotEvaluated");

            migrationBuilder.AddColumn<int>(
                name: "rule_version",
                table: "monitoring_rules",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "threshold_currency_code",
                table: "monitoring_rules",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "threshold_unit",
                table: "monitoring_rules",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Units");

            migrationBuilder.AddColumn<string>(
                name: "acknowledge_notes",
                table: "monitoring_alerts",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "category_snapshot",
                table: "monitoring_alerts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "comparison_snapshot",
                table: "monitoring_alerts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "currency_code_snapshot",
                table: "monitoring_alerts",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "dismiss_reason",
                table: "monitoring_alerts",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "dismissed_at_utc",
                table: "monitoring_alerts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "dismissed_by",
                table: "monitoring_alerts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "evidence_availability_status",
                table: "monitoring_alerts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "Authoritative");

            migrationBuilder.AddColumn<DateTime>(
                name: "evidence_timestamp_utc",
                table: "monitoring_alerts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "fx_provenance_snapshot",
                table: "monitoring_alerts",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "metric_snapshot",
                table: "monitoring_alerts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "occurrence_count",
                table: "monitoring_alerts",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<Guid>(
                name: "resolved_by",
                table: "monitoring_alerts",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "rule_name_snapshot",
                table: "monitoring_alerts",
                type: "character varying(150)",
                maxLength: 150,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "rule_version_snapshot",
                table: "monitoring_alerts",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<decimal>(
                name: "threshold_snapshot",
                table: "monitoring_alerts",
                type: "numeric(28,8)",
                precision: 28,
                scale: 8,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "threshold_unit_snapshot",
                table: "monitoring_alerts",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "monitoring_evaluation_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    client_id = table.Column<Guid>(type: "uuid", nullable: false),
                    facility_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rule_name_snapshot = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    rule_version_snapshot = table.Column<int>(type: "integer", nullable: false),
                    metric_snapshot = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    category_snapshot = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    trigger_source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    started_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    completed_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    outcome = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    observations_count = table.Column<int>(type: "integer", nullable: false),
                    breaches_count = table.Column<int>(type: "integer", nullable: false),
                    alerts_created_count = table.Column<int>(type: "integer", nullable: false),
                    alerts_updated_count = table.Column<int>(type: "integer", nullable: false),
                    alerts_reopened_count = table.Column<int>(type: "integer", nullable: false),
                    alerts_auto_resolved_count = table.Column<int>(type: "integer", nullable: false),
                    deduplicated_count = table.Column<int>(type: "integer", nullable: false),
                    insufficient_evidence_count = table.Column<int>(type: "integer", nullable: false),
                    evidence_basis = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    error_message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    evaluated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_monitoring_evaluation_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_monitoring_evaluation_runs_monitoring_rules_rule_id_client_",
                        columns: x => new { x.rule_id, x.client_id, x.facility_id },
                        principalTable: "monitoring_rules",
                        principalColumns: new[] { "id", "client_id", "facility_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_monitoring_evaluation_runs_facility_id_client_id_started_at",
                table: "monitoring_evaluation_runs",
                columns: new[] { "facility_id", "client_id", "started_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_monitoring_evaluation_runs_rule_id_client_id_facility_id",
                table: "monitoring_evaluation_runs",
                columns: new[] { "rule_id", "client_id", "facility_id" });

            migrationBuilder.CreateIndex(
                name: "ix_monitoring_evaluation_runs_rule_id_started_at_utc",
                table: "monitoring_evaluation_runs",
                columns: new[] { "rule_id", "started_at_utc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "monitoring_evaluation_runs");

            migrationBuilder.DropColumn(
                name: "category",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "cooldown_minutes",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "effective_from_utc",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "effective_to_utc",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "evaluation_window_days",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "last_evaluated_at_utc",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "last_evaluation_error",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "last_evaluation_status",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "rule_version",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "threshold_currency_code",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "threshold_unit",
                table: "monitoring_rules");

            migrationBuilder.DropColumn(
                name: "acknowledge_notes",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "category_snapshot",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "comparison_snapshot",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "currency_code_snapshot",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "dismiss_reason",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "dismissed_at_utc",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "dismissed_by",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "evidence_availability_status",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "evidence_timestamp_utc",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "fx_provenance_snapshot",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "metric_snapshot",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "occurrence_count",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "resolved_by",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "rule_name_snapshot",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "rule_version_snapshot",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "threshold_snapshot",
                table: "monitoring_alerts");

            migrationBuilder.DropColumn(
                name: "threshold_unit_snapshot",
                table: "monitoring_alerts");
        }
    }
}
