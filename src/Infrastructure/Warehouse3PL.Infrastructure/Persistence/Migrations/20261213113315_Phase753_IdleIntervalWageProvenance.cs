using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase753_IdleIntervalWageProvenance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "currency_code",
                table: "worker_idle_interval_records",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "hourly_wage_rate",
                table: "worker_idle_interval_records",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "wage_provenance_status",
                table: "worker_idle_interval_records",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "currency_code",
                table: "worker_idle_interval_records");

            migrationBuilder.DropColumn(
                name: "hourly_wage_rate",
                table: "worker_idle_interval_records");

            migrationBuilder.DropColumn(
                name: "wage_provenance_status",
                table: "worker_idle_interval_records");
        }
    }
}
