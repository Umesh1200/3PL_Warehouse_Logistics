using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM2_3_R01_R04_IntegrityAndSerialization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_packaging_units_items_item_id",
                table: "packaging_units");

            migrationBuilder.DropIndex(
                name: "ix_packaging_units_item_id_normalized_barcode",
                table: "packaging_units");

            migrationBuilder.DropIndex(
                name: "ix_item_barcodes_client_id_normalized_barcode_value",
                table: "item_barcodes");

            migrationBuilder.AddColumn<Guid>(
                name: "client_id",
                table: "packaging_units",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            // Deterministic backfill of packaging_units.client_id from items.client_id
            migrationBuilder.Sql(@"
UPDATE packaging_units pu
SET client_id = i.client_id
FROM items i
WHERE pu.item_id = i.item_id
  AND pu.client_id = '00000000-0000-0000-0000-000000000000';

DO $$
DECLARE
    dup_barcodes text;
    dup_pkg_barcodes text;
    cross_sku_barcodes text;
    cat_cycles integer;
BEGIN
    SELECT string_agg(client_id::text || ':' || normalized_barcode_value || ' (' || cnt || ')', ', ')
    INTO dup_barcodes
    FROM (
        SELECT client_id, normalized_barcode_value, COUNT(*) AS cnt
        FROM item_barcodes
        GROUP BY client_id, normalized_barcode_value
        HAVING COUNT(*) > 1
    ) t;
    IF dup_barcodes IS NOT NULL THEN
        RAISE EXCEPTION 'MDM-2.3 R03 preflight failed: duplicate item_barcodes (active or historical) detected: %', dup_barcodes;
    END IF;

    SELECT string_agg(client_id::text || ':' || normalized_barcode || ' (' || cnt || ')', ', ')
    INTO dup_pkg_barcodes
    FROM (
        SELECT client_id, normalized_barcode, COUNT(*) AS cnt
        FROM packaging_units
        WHERE normalized_barcode IS NOT NULL
        GROUP BY client_id, normalized_barcode
        HAVING COUNT(*) > 1
    ) t;
    IF dup_pkg_barcodes IS NOT NULL THEN
        RAISE EXCEPTION 'MDM-2.3 R03 preflight failed: duplicate packaging_units barcodes within tenant detected: %', dup_pkg_barcodes;
    END IF;

    SELECT string_agg(i.client_id::text || ':' || i.normalized_sku, ', ')
    INTO cross_sku_barcodes
    FROM items i
    WHERE EXISTS (
        SELECT 1 FROM item_barcodes b
        WHERE b.client_id = i.client_id AND b.item_id <> i.item_id AND b.normalized_barcode_value = i.normalized_sku
    ) OR EXISTS (
        SELECT 1 FROM packaging_units p
        WHERE p.client_id = i.client_id AND p.item_id <> i.item_id AND p.normalized_barcode = i.normalized_sku
    );
    IF cross_sku_barcodes IS NOT NULL THEN
        RAISE EXCEPTION 'MDM-2.3 R03 preflight failed: cross-item SKU vs barcode collisions detected: %', cross_sku_barcodes;
    END IF;

    WITH RECURSIVE cat_walk AS (
        SELECT category_id, parent_category_id, ARRAY[category_id] AS path, 1 AS depth, FALSE AS has_cycle
        FROM item_categories
        UNION ALL
        SELECT c.category_id, c.parent_category_id, cw.path || c.category_id, cw.depth + 1, c.category_id = ANY(cw.path)
        FROM item_categories c
        JOIN cat_walk cw ON c.category_id = cw.parent_category_id
        WHERE NOT cw.has_cycle AND cw.depth < 65
    )
    SELECT COUNT(*) INTO cat_cycles FROM cat_walk WHERE has_cycle OR depth > 64;
    IF cat_cycles > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 R04 preflight failed: % category hierarchy cycle or depth > 64 violation(s) detected.', cat_cycles;
    END IF;
END $$;
");

            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION fn_item_categories_prevent_cycle() RETURNS trigger AS $$
DECLARE
    found_cycle boolean;
BEGIN
    IF NEW.parent_category_id IS NOT NULL THEN
        PERFORM pg_advisory_xact_lock(hashtextextended('GLOBAL_HIERARCHY_RULES', 0::bigint));
        IF NEW.parent_category_id = NEW.category_id THEN
            RAISE EXCEPTION 'Category cannot be its own parent.';
        END IF;
        WITH RECURSIVE ancestors AS (
            SELECT category_id, parent_category_id, 1 AS depth
            FROM item_categories
            WHERE category_id = NEW.parent_category_id
            UNION ALL
            SELECT c.category_id, c.parent_category_id, a.depth + 1
            FROM item_categories c
            JOIN ancestors a ON c.category_id = a.parent_category_id
            WHERE a.depth < 65
        )
        SELECT EXISTS (SELECT 1 FROM ancestors WHERE category_id = NEW.category_id OR depth > 64) INTO found_cycle;
        IF found_cycle THEN
            RAISE EXCEPTION 'Cycle detected or maximum hierarchy depth (64) exceeded in item_categories.';
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
");

            migrationBuilder.CreateIndex(
                name: "ix_packaging_units_client_id_item_id",
                table: "packaging_units",
                columns: new[] { "client_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_packaging_units_client_id_normalized_barcode",
                table: "packaging_units",
                columns: new[] { "client_id", "normalized_barcode" },
                unique: true,
                filter: "normalized_barcode IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_client_id_normalized_barcode_value",
                table: "item_barcodes",
                columns: new[] { "client_id", "normalized_barcode_value" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_packaging_units_items_client_id_item_id",
                table: "packaging_units",
                columns: new[] { "client_id", "item_id" },
                principalTable: "items",
                principalColumns: new[] { "client_id", "item_id" },
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_packaging_units_items_client_id_item_id",
                table: "packaging_units");

            migrationBuilder.DropIndex(
                name: "ix_packaging_units_client_id_item_id",
                table: "packaging_units");

            migrationBuilder.DropIndex(
                name: "ix_packaging_units_client_id_normalized_barcode",
                table: "packaging_units");

            migrationBuilder.DropIndex(
                name: "ix_item_barcodes_client_id_normalized_barcode_value",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "client_id",
                table: "packaging_units");

            migrationBuilder.CreateIndex(
                name: "ix_packaging_units_item_id_normalized_barcode",
                table: "packaging_units",
                columns: new[] { "item_id", "normalized_barcode" },
                unique: true,
                filter: "normalized_barcode IS NOT NULL AND is_active = TRUE");

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_client_id_normalized_barcode_value",
                table: "item_barcodes",
                columns: new[] { "client_id", "normalized_barcode_value" },
                unique: true,
                filter: "is_active = TRUE");

            migrationBuilder.AddForeignKey(
                name: "fk_packaging_units_items_item_id",
                table: "packaging_units",
                column: "item_id",
                principalTable: "items",
                principalColumn: "item_id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
