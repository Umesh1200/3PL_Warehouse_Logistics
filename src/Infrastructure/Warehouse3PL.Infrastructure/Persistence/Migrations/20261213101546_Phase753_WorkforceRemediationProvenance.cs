using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase753_WorkforceRemediationProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "event_calendar_status",
                table: "worker_task_execution_logs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "event_facility_timezone",
                table: "worker_task_execution_logs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "event_has_authoritative_schedule",
                table: "worker_task_execution_logs",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "event_is_overnight_shift",
                table: "worker_task_execution_logs",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "event_is_working_day",
                table: "worker_task_execution_logs",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "event_scheduled_break_minutes",
                table: "worker_task_execution_logs",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "event_shift_minutes",
                table: "worker_task_execution_logs",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "event_shift_minutes_source",
                table: "worker_task_execution_logs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "evaluation_mode",
                table: "daily_worker_productivity_summaries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "has_authoritative_break_config",
                table: "daily_worker_productivity_summaries",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_overnight_shift",
                table: "daily_worker_productivity_summaries",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "schedule_basis",
                table: "daily_worker_productivity_summaries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "event_calendar_status",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "event_facility_timezone",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "event_has_authoritative_schedule",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "event_is_overnight_shift",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "event_is_working_day",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "event_scheduled_break_minutes",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "event_shift_minutes",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "event_shift_minutes_source",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "evaluation_mode",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "has_authoritative_break_config",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "is_overnight_shift",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "schedule_basis",
                table: "daily_worker_productivity_summaries");
        }
    }
}
