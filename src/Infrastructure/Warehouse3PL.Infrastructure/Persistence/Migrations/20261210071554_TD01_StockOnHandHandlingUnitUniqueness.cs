using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TD01_StockOnHandHandlingUnitUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // TD-01 Migration Safety: Fail closed with actionable diagnostics if duplicate 6-tuple
            // stock_on_hand records (including NULL lot_id / handling_unit_id duplicates) exist.
            // Never silently delete or merge physical inventory balances!
            migrationBuilder.Sql(@"
DO $$
DECLARE
    dup_count integer;
BEGIN
    SELECT COUNT(*) INTO dup_count
    FROM (
        SELECT client_id, facility_id, item_id, location_id,
               COALESCE(lot_id, '00000000-0000-0000-0000-000000000000'::uuid) AS eff_lot_id,
               COALESCE(handling_unit_id, '00000000-0000-0000-0000-000000000000'::uuid) AS eff_hu_id
        FROM stock_on_hand
        GROUP BY client_id, facility_id, item_id, location_id,
                 COALESCE(lot_id, '00000000-0000-0000-0000-000000000000'::uuid),
                 COALESCE(handling_unit_id, '00000000-0000-0000-0000-000000000000'::uuid)
        HAVING COUNT(*) > 1
    ) d;

    IF dup_count > 0 THEN
        RAISE EXCEPTION 'TD-01 migration aborted: % duplicate stock_on_hand 6-tuple identity group(s) detected (client_id, facility_id, item_id, location_id, lot_id, handling_unit_id). Reconcile duplicates via audited inventory adjustments before applying uq_stock_on_hand_identity.', dup_count;
    END IF;
END $$;");

            migrationBuilder.DropIndex(
                name: "ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot",
                table: "stock_on_hand");

            migrationBuilder.CreateIndex(
                name: "uq_stock_on_hand_identity",
                table: "stock_on_hand",
                columns: new[] { "client_id", "facility_id", "item_id", "location_id", "lot_id", "handling_unit_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Rollback safety: refuse silent data loss if multiple distinct handling units share a 5-tuple location+lot
            migrationBuilder.Sql(@"
DO $$
DECLARE
    collision_count integer;
BEGIN
    SELECT COUNT(*) INTO collision_count
    FROM (
        SELECT client_id, facility_id, item_id, location_id, lot_id
        FROM stock_on_hand
        WHERE lot_id IS NOT NULL
        GROUP BY client_id, facility_id, item_id, location_id, lot_id
        HAVING COUNT(*) > 1
    ) c;

    IF collision_count > 0 THEN
        RAISE EXCEPTION 'TD-01 rollback aborted: % stock_on_hand group(s) contain multiple handling-unit records at the same (client_id, facility_id, item_id, location_id, lot_id). Relocate or consolidate handling units before rolling back TD-01.', collision_count;
    END IF;
END $$;");

            migrationBuilder.DropIndex(
                name: "uq_stock_on_hand_identity",
                table: "stock_on_hand");

            migrationBuilder.CreateIndex(
                name: "ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot",
                table: "stock_on_hand",
                columns: new[] { "client_id", "facility_id", "item_id", "location_id", "lot_id" },
                unique: true);
        }
    }
}
