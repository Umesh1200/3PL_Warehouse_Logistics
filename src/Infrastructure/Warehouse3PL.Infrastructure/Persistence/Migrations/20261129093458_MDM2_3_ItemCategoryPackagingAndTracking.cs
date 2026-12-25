using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM2_3_ItemCategoryPackagingAndTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_item_barcodes_items_item_id",
                table: "item_barcodes");

            migrationBuilder.DropIndex(
                name: "ix_item_categories_parent_category_id",
                table: "item_categories");

            migrationBuilder.DropIndex(
                name: "ix_item_barcodes_item_id",
                table: "item_barcodes");

            migrationBuilder.AddColumn<int>(
                name: "config_revision",
                table: "packaging_units",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "created_at",
                table: "packaging_units",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<Guid>(
                name: "created_by",
                table: "packaging_units",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                table: "packaging_units",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "normalized_barcode",
                table: "packaging_units",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "uom_code",
                table: "packaging_units",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "EA");

            migrationBuilder.AddColumn<DateTime>(
                name: "updated_at",
                table: "packaging_units",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "updated_by",
                table: "packaging_units",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<bool>(
                name: "allow_planar_rotation",
                table: "items",
                type: "boolean",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.AddColumn<string>(
                name: "base_uom_code",
                table: "items",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "EA");

            migrationBuilder.AddColumn<int>(
                name: "config_revision",
                table: "items",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "country_of_origin",
                table: "items",
                type: "character varying(2)",
                maxLength: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "hazard_classification",
                table: "items",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "None");

            migrationBuilder.AddColumn<string>(
                name: "hs_tariff_code",
                table: "items",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "min_receiving_shelf_life_days",
                table: "items",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "min_shipping_shelf_life_days",
                table: "items",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "normalized_sku",
                table: "items",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "unit_price_currency_code",
                table: "items",
                type: "character varying(3)",
                maxLength: 3,
                nullable: false,
                defaultValue: "USD");

            migrationBuilder.AddColumn<string>(
                name: "category_code",
                table: "item_categories",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "config_revision",
                table: "item_categories",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "created_at",
                table: "item_categories",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<Guid>(
                name: "created_by",
                table: "item_categories",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "item_categories",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                table: "item_categories",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "normalized_category_code",
                table: "item_categories",
                type: "character varying(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "normalized_category_name",
                table: "item_categories",
                type: "character varying(150)",
                maxLength: 150,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "updated_at",
                table: "item_categories",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "updated_by",
                table: "item_categories",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "client_id",
                table: "item_barcodes",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<DateTime>(
                name: "created_at",
                table: "item_barcodes",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<Guid>(
                name: "created_by",
                table: "item_barcodes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                table: "item_barcodes",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "normalized_barcode_value",
                table: "item_barcodes",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "packaging_unit_id",
                table: "item_barcodes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "updated_at",
                table: "item_barcodes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "updated_by",
                table: "item_barcodes",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "config_revision",
                table: "inventory_serials",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "normalized_serial_number",
                table: "inventory_serials",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "config_revision",
                table: "inventory_lots",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "normalized_lot_number",
                table: "inventory_lots",
                type: "character varying(100)",
                maxLength: 100,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "qa_updated_at",
                table: "inventory_lots",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "qa_updated_by",
                table: "inventory_lots",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql(@"
DO $$
DECLARE
    sku_dups INTEGER;
    barcode_dups INTEGER;
    primary_dups INTEGER;
    pkg_level_dups INTEGER;
    pkg_barcode_dups INTEGER;
    lot_dups INTEGER;
    serial_dups INTEGER;
    cat_dups INTEGER;
BEGIN
    SELECT COUNT(*) INTO sku_dups FROM (
        SELECT client_id, UPPER(BTRIM(sku)) FROM items GROUP BY 1, 2 HAVING COUNT(*) > 1
    ) d;
    IF sku_dups > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 preflight failed: % normalized SKU collision(s) detected in items.', sku_dups;
    END IF;

    SELECT COUNT(*) INTO barcode_dups FROM (
        SELECT i.client_id, UPPER(BTRIM(b.barcode_value)) FROM item_barcodes b
        JOIN items i ON i.item_id = b.item_id
        WHERE b.is_active = TRUE
        GROUP BY 1, 2 HAVING COUNT(*) > 1
    ) d;
    IF barcode_dups > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 preflight failed: % active barcode collision(s) detected in item_barcodes.', barcode_dups;
    END IF;

    SELECT COUNT(*) INTO primary_dups FROM (
        SELECT item_id FROM item_barcodes WHERE is_primary = TRUE AND is_active = TRUE GROUP BY item_id HAVING COUNT(*) > 1
    ) d;
    IF primary_dups > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 preflight failed: % item(s) have multiple active primary barcodes.', primary_dups;
    END IF;

    SELECT COUNT(*) INTO pkg_level_dups FROM (
        SELECT item_id, unit_level FROM packaging_units WHERE is_active = TRUE GROUP BY 1, 2 HAVING COUNT(*) > 1
    ) d;
    IF pkg_level_dups > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 preflight failed: % duplicate active packaging unit_level row(s) detected.', pkg_level_dups;
    END IF;

    SELECT COUNT(*) INTO pkg_barcode_dups FROM (
        SELECT item_id, UPPER(BTRIM(barcode)) FROM packaging_units
        WHERE is_active = TRUE AND barcode IS NOT NULL AND BTRIM(barcode) <> ''
        GROUP BY 1, 2 HAVING COUNT(*) > 1
    ) d;
    IF pkg_barcode_dups > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 preflight failed: % duplicate packaging barcode(s) detected.', pkg_barcode_dups;
    END IF;

    SELECT COUNT(*) INTO lot_dups FROM (
        SELECT item_id, UPPER(BTRIM(lot_number)) FROM inventory_lots GROUP BY 1, 2 HAVING COUNT(*) > 1
    ) d;
    IF lot_dups > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 preflight failed: % normalized lot collision(s) detected in inventory_lots.', lot_dups;
    END IF;

    SELECT COUNT(*) INTO serial_dups FROM (
        SELECT item_id, UPPER(BTRIM(serial_number)) FROM inventory_serials GROUP BY 1, 2 HAVING COUNT(*) > 1
    ) d;
    IF serial_dups > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 preflight failed: % normalized serial collision(s) detected in inventory_serials.', serial_dups;
    END IF;

    SELECT COUNT(*) INTO cat_dups FROM (
        SELECT COALESCE(parent_category_id, 0), UPPER(BTRIM(category_name)) FROM item_categories GROUP BY 1, 2 HAVING COUNT(*) > 1
    ) d;
    IF cat_dups > 0 THEN
        RAISE EXCEPTION 'MDM-2.3 preflight failed: % duplicate sibling category name(s) detected in item_categories.', cat_dups;
    END IF;
END $$;

UPDATE items SET normalized_sku = UPPER(BTRIM(sku)) WHERE normalized_sku = '';
UPDATE item_barcodes b
SET client_id = i.client_id,
    normalized_barcode_value = UPPER(BTRIM(b.barcode_value)),
    created_at = CASE WHEN b.created_at < TIMESTAMPTZ '1970-01-02' THEN NOW() ELSE b.created_at END
FROM items i
WHERE b.item_id = i.item_id;
UPDATE packaging_units
SET normalized_barcode = NULLIF(UPPER(BTRIM(barcode)), ''),
    created_at = CASE WHEN created_at < TIMESTAMPTZ '1970-01-02' THEN NOW() ELSE created_at END;
UPDATE item_categories
SET category_code = 'CAT-' || category_id,
    normalized_category_code = 'CAT-' || category_id,
    normalized_category_name = UPPER(BTRIM(category_name)),
    created_at = CASE WHEN created_at < TIMESTAMPTZ '1970-01-02' THEN NOW() ELSE created_at END
WHERE normalized_category_code = '';
UPDATE inventory_lots SET normalized_lot_number = UPPER(BTRIM(lot_number)) WHERE normalized_lot_number = '';
UPDATE inventory_serials SET normalized_serial_number = UPPER(BTRIM(serial_number)) WHERE normalized_serial_number = '';
");

            migrationBuilder.AddUniqueConstraint(
                name: "ak_items_client_id_id",
                table: "items",
                columns: new[] { "client_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_packaging_units_item_id_normalized_barcode",
                table: "packaging_units",
                columns: new[] { "item_id", "normalized_barcode" },
                unique: true,
                filter: "normalized_barcode IS NOT NULL AND is_active = TRUE");

            migrationBuilder.CreateIndex(
                name: "ix_packaging_units_item_id_unit_level",
                table: "packaging_units",
                columns: new[] { "item_id", "unit_level" },
                unique: true,
                filter: "is_active = TRUE");

            migrationBuilder.AddCheckConstraint(
                name: "ck_packaging_units_conversion_qty",
                table: "packaging_units",
                sql: "conversion_qty > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_packaging_units_nonneg_dims",
                table: "packaging_units",
                sql: "weight_kg >= 0 AND length_cm >= 0 AND width_cm >= 0 AND height_cm >= 0 AND volume_cm3 >= 0");

            migrationBuilder.CreateIndex(
                name: "ix_items_client_id_item_id",
                table: "items",
                columns: new[] { "client_id", "item_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_items_client_id_normalized_sku",
                table: "items",
                columns: new[] { "client_id", "normalized_sku" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_items_nonneg_metrics",
                table: "items",
                sql: "unit_price >= 0 AND weight_kg >= 0 AND length_cm >= 0 AND width_cm >= 0 AND height_cm >= 0 AND volume_cm3 >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_items_shelf_life",
                table: "items",
                sql: "shelf_life_days >= 0 AND min_receiving_shelf_life_days >= 0 AND min_shipping_shelf_life_days >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_items_stackability",
                table: "items",
                sql: "stackability_factor >= 1");

            migrationBuilder.CreateIndex(
                name: "ix_item_categories_normalized_category_code",
                table: "item_categories",
                column: "normalized_category_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_item_categories_parent_category_id_normalized_category_name",
                table: "item_categories",
                columns: new[] { "parent_category_id", "normalized_category_name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_client_id_item_id",
                table: "item_barcodes",
                columns: new[] { "client_id", "item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_client_id_normalized_barcode_value",
                table: "item_barcodes",
                columns: new[] { "client_id", "normalized_barcode_value" },
                unique: true,
                filter: "is_active = TRUE");

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_item_id_primary",
                table: "item_barcodes",
                column: "item_id",
                unique: true,
                filter: "is_primary = TRUE AND is_active = TRUE");

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_packaging_unit_id",
                table: "item_barcodes",
                column: "packaging_unit_id");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_serials_item_id_normalized_serial_number",
                table: "inventory_serials",
                columns: new[] { "item_id", "normalized_serial_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_inventory_lots_item_id_normalized_lot_number",
                table: "inventory_lots",
                columns: new[] { "item_id", "normalized_lot_number" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_lots_dates",
                table: "inventory_lots",
                sql: "expiry_date IS NULL OR mfg_date IS NULL OR expiry_date >= mfg_date");

            migrationBuilder.AddForeignKey(
                name: "fk_item_barcodes_items_client_id_item_id",
                table: "item_barcodes",
                columns: new[] { "client_id", "item_id" },
                principalTable: "items",
                principalColumns: new[] { "client_id", "item_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_item_barcodes_packaging_units_packaging_unit_id",
                table: "item_barcodes",
                column: "packaging_unit_id",
                principalTable: "packaging_units",
                principalColumn: "unit_id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.Sql(@"
CREATE OR REPLACE FUNCTION fn_item_categories_prevent_cycle()
RETURNS TRIGGER AS $$
DECLARE
    cur_parent INTEGER;
    hops INTEGER := 0;
BEGIN
    IF NEW.parent_category_id IS NULL THEN
        RETURN NEW;
    END IF;
    IF NEW.parent_category_id = NEW.category_id THEN
        RAISE EXCEPTION 'Category % cannot be its own parent (MDM-2.3 cycle guard).', NEW.category_id;
    END IF;
    cur_parent := NEW.parent_category_id;
    WHILE cur_parent IS NOT NULL LOOP
        hops := hops + 1;
        IF hops > 64 THEN
            RAISE EXCEPTION 'Category hierarchy depth/cycle limit exceeded at category %.', NEW.category_id;
        END IF;
        IF cur_parent = NEW.category_id THEN
            RAISE EXCEPTION 'Cycle detected in item_categories hierarchy involving category %.', NEW.category_id;
        END IF;
        SELECT parent_category_id INTO cur_parent FROM item_categories WHERE category_id = cur_parent;
    END LOOP;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_item_categories_prevent_cycle ON item_categories;
CREATE TRIGGER trg_item_categories_prevent_cycle
BEFORE INSERT OR UPDATE OF parent_category_id ON item_categories
FOR EACH ROW
EXECUTE FUNCTION fn_item_categories_prevent_cycle();
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DROP TRIGGER IF EXISTS trg_item_categories_prevent_cycle ON item_categories;
DROP FUNCTION IF EXISTS fn_item_categories_prevent_cycle();
");
            migrationBuilder.DropForeignKey(
                name: "fk_item_barcodes_items_client_id_item_id",
                table: "item_barcodes");

            migrationBuilder.DropForeignKey(
                name: "fk_item_barcodes_packaging_units_packaging_unit_id",
                table: "item_barcodes");

            migrationBuilder.DropIndex(
                name: "ix_packaging_units_item_id_normalized_barcode",
                table: "packaging_units");

            migrationBuilder.DropIndex(
                name: "ix_packaging_units_item_id_unit_level",
                table: "packaging_units");

            migrationBuilder.DropCheckConstraint(
                name: "ck_packaging_units_conversion_qty",
                table: "packaging_units");

            migrationBuilder.DropCheckConstraint(
                name: "ck_packaging_units_nonneg_dims",
                table: "packaging_units");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_items_client_id_id",
                table: "items");

            migrationBuilder.DropIndex(
                name: "ix_items_client_id_item_id",
                table: "items");

            migrationBuilder.DropIndex(
                name: "ix_items_client_id_normalized_sku",
                table: "items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_items_nonneg_metrics",
                table: "items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_items_shelf_life",
                table: "items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_items_stackability",
                table: "items");

            migrationBuilder.DropIndex(
                name: "ix_item_categories_normalized_category_code",
                table: "item_categories");

            migrationBuilder.DropIndex(
                name: "ix_item_categories_parent_category_id_normalized_category_name",
                table: "item_categories");

            migrationBuilder.DropIndex(
                name: "ix_item_barcodes_client_id_item_id",
                table: "item_barcodes");

            migrationBuilder.DropIndex(
                name: "ix_item_barcodes_client_id_normalized_barcode_value",
                table: "item_barcodes");

            migrationBuilder.DropIndex(
                name: "ix_item_barcodes_item_id_primary",
                table: "item_barcodes");

            migrationBuilder.DropIndex(
                name: "ix_item_barcodes_packaging_unit_id",
                table: "item_barcodes");

            migrationBuilder.DropIndex(
                name: "ix_inventory_serials_item_id_normalized_serial_number",
                table: "inventory_serials");

            migrationBuilder.DropIndex(
                name: "ix_inventory_lots_item_id_normalized_lot_number",
                table: "inventory_lots");

            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_lots_dates",
                table: "inventory_lots");

            migrationBuilder.DropColumn(
                name: "config_revision",
                table: "packaging_units");

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "packaging_units");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "packaging_units");

            migrationBuilder.DropColumn(
                name: "is_active",
                table: "packaging_units");

            migrationBuilder.DropColumn(
                name: "normalized_barcode",
                table: "packaging_units");

            migrationBuilder.DropColumn(
                name: "uom_code",
                table: "packaging_units");

            migrationBuilder.DropColumn(
                name: "updated_at",
                table: "packaging_units");

            migrationBuilder.DropColumn(
                name: "updated_by",
                table: "packaging_units");

            migrationBuilder.DropColumn(
                name: "base_uom_code",
                table: "items");

            migrationBuilder.DropColumn(
                name: "config_revision",
                table: "items");

            migrationBuilder.DropColumn(
                name: "country_of_origin",
                table: "items");

            migrationBuilder.DropColumn(
                name: "hazard_classification",
                table: "items");

            migrationBuilder.DropColumn(
                name: "hs_tariff_code",
                table: "items");

            migrationBuilder.DropColumn(
                name: "min_receiving_shelf_life_days",
                table: "items");

            migrationBuilder.DropColumn(
                name: "min_shipping_shelf_life_days",
                table: "items");

            migrationBuilder.DropColumn(
                name: "normalized_sku",
                table: "items");

            migrationBuilder.DropColumn(
                name: "unit_price_currency_code",
                table: "items");

            migrationBuilder.DropColumn(
                name: "category_code",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "config_revision",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "description",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "is_active",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "normalized_category_code",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "normalized_category_name",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "updated_at",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "updated_by",
                table: "item_categories");

            migrationBuilder.DropColumn(
                name: "client_id",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "created_at",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "created_by",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "is_active",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "normalized_barcode_value",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "packaging_unit_id",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "updated_at",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "updated_by",
                table: "item_barcodes");

            migrationBuilder.DropColumn(
                name: "config_revision",
                table: "inventory_serials");

            migrationBuilder.DropColumn(
                name: "normalized_serial_number",
                table: "inventory_serials");

            migrationBuilder.DropColumn(
                name: "config_revision",
                table: "inventory_lots");

            migrationBuilder.DropColumn(
                name: "normalized_lot_number",
                table: "inventory_lots");

            migrationBuilder.DropColumn(
                name: "qa_updated_at",
                table: "inventory_lots");

            migrationBuilder.DropColumn(
                name: "qa_updated_by",
                table: "inventory_lots");

            migrationBuilder.AlterColumn<bool>(
                name: "allow_planar_rotation",
                table: "items",
                type: "boolean",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: true);

            migrationBuilder.CreateIndex(
                name: "ix_item_categories_parent_category_id",
                table: "item_categories",
                column: "parent_category_id");

            migrationBuilder.CreateIndex(
                name: "ix_item_barcodes_item_id",
                table: "item_barcodes",
                column: "item_id");

            migrationBuilder.AddForeignKey(
                name: "fk_item_barcodes_items_item_id",
                table: "item_barcodes",
                column: "item_id",
                principalTable: "items",
                principalColumn: "item_id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
