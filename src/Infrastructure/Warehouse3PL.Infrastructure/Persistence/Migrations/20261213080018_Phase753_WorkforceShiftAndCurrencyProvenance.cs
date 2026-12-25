using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase753_WorkforceShiftAndCurrencyProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "worker_task_execution_logs",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "facility_local_date",
                table: "worker_task_execution_logs",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "standard_evaluation_source",
                table: "worker_task_execution_logs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "wage_provenance_status",
                table: "worker_task_execution_logs",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "labor_standard_profiles",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "default_scheduled_break_minutes",
                table: "labor_standard_profiles",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "default_shift_minutes",
                table: "labor_standard_profiles",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "standard_hourly_wage_rate",
                table: "labor_standard_profiles",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "calendar_status",
                table: "daily_worker_productivity_summaries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "daily_worker_productivity_summaries",
                type: "character varying(3)",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "facility_local_date",
                table: "daily_worker_productivity_summaries",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "facility_timezone",
                table: "daily_worker_productivity_summaries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "has_authoritative_schedule",
                table: "daily_worker_productivity_summaries",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_working_day",
                table: "daily_worker_productivity_summaries",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_calculated_at_utc",
                table: "daily_worker_productivity_summaries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "observed_break_minutes",
                table: "daily_worker_productivity_summaries",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "overtime_minutes",
                table: "daily_worker_productivity_summaries",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "shift_minutes_source",
                table: "daily_worker_productivity_summaries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "unobserved_minutes",
                table: "daily_worker_productivity_summaries",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "wage_provenance_status",
                table: "daily_worker_productivity_summaries",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "facility_local_date",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "standard_evaluation_source",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "wage_provenance_status",
                table: "worker_task_execution_logs");

            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "labor_standard_profiles");

            migrationBuilder.DropColumn(
                name: "default_scheduled_break_minutes",
                table: "labor_standard_profiles");

            migrationBuilder.DropColumn(
                name: "default_shift_minutes",
                table: "labor_standard_profiles");

            migrationBuilder.DropColumn(
                name: "standard_hourly_wage_rate",
                table: "labor_standard_profiles");

            migrationBuilder.DropColumn(
                name: "calendar_status",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "facility_local_date",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "facility_timezone",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "has_authoritative_schedule",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "is_working_day",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "last_calculated_at_utc",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "observed_break_minutes",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "overtime_minutes",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "shift_minutes_source",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "unobserved_minutes",
                table: "daily_worker_productivity_summaries");

            migrationBuilder.DropColumn(
                name: "wage_provenance_status",
                table: "daily_worker_productivity_summaries");
        }
    }
}
