using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM2_5_C01_C02_MicroPatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "released_by_user_id",
                table: "pick_waves",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_pick_waves_released_by_user_id",
                table: "pick_waves",
                column: "released_by_user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_pick_waves_users_released_by_user_id",
                table: "pick_waves",
                column: "released_by_user_id",
                principalTable: "users",
                principalColumn: "user_id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_pick_waves_users_released_by_user_id",
                table: "pick_waves");

            migrationBuilder.DropIndex(
                name: "ix_pick_waves_released_by_user_id",
                table: "pick_waves");

            migrationBuilder.DropColumn(
                name: "released_by_user_id",
                table: "pick_waves");
        }
    }
}
