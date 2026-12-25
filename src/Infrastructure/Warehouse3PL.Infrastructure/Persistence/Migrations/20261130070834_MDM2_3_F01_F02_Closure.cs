using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM2_3_F01_F02_Closure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "qty_qa_held",
                table: "stock_on_hand",
                type: "numeric(14,4)",
                precision: 14,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "qty_qa_quarantined",
                table: "stock_on_hand",
                type: "numeric(14,4)",
                precision: 14,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.Sql(@"
DO $$
DECLARE
    cross_ib_pu text;
BEGIN
    SELECT string_agg(b.client_id::text || ':' || b.normalized_barcode_value, ', ')
    INTO cross_ib_pu
    FROM item_barcodes b
    JOIN packaging_units p
      ON p.client_id = b.client_id
     AND p.normalized_barcode = b.normalized_barcode_value
     AND p.item_id <> b.item_id;
    IF cross_ib_pu IS NOT NULL THEN
        RAISE EXCEPTION 'MDM-2.3 F01 preflight failed: cross-item ItemBarcode vs PackagingUnit collisions detected: %', cross_ib_pu;
    END IF;
END $$;

ALTER TABLE stock_on_hand
    ADD CONSTRAINT ck_stock_on_hand_qa_held_nonneg CHECK (qty_qa_held >= 0),
    ADD CONSTRAINT ck_stock_on_hand_qa_quarantined_nonneg CHECK (qty_qa_quarantined >= 0);

CREATE OR REPLACE FUNCTION fn_enforce_tenant_barcode_namespace() RETURNS trigger AS $$
DECLARE
    norm_val text;
BEGIN
    IF TG_TABLE_NAME = 'items' THEN
        norm_val := NEW.normalized_sku;
        IF norm_val IS NOT NULL AND norm_val <> '' THEN
            PERFORM pg_advisory_xact_lock(hashtextextended('CLIENT_IDENTIFIER:' || replace(NEW.client_id::text, '-', '') || ':' || norm_val, 0::bigint));
            IF EXISTS (SELECT 1 FROM item_barcodes b WHERE b.client_id = NEW.client_id AND b.item_id <> NEW.item_id AND b.normalized_barcode_value = norm_val)
               OR EXISTS (SELECT 1 FROM packaging_units p WHERE p.client_id = NEW.client_id AND p.item_id <> NEW.item_id AND p.normalized_barcode = norm_val) THEN
                RAISE EXCEPTION 'MDM23_F01_NAMESPACE_COLLISION: SKU % collides with an existing barcode for client %.', norm_val, NEW.client_id;
            END IF;
        END IF;
    ELSIF TG_TABLE_NAME = 'item_barcodes' THEN
        norm_val := NEW.normalized_barcode_value;
        IF norm_val IS NOT NULL AND norm_val <> '' THEN
            PERFORM pg_advisory_xact_lock(hashtextextended('CLIENT_IDENTIFIER:' || replace(NEW.client_id::text, '-', '') || ':' || norm_val, 0::bigint));
            IF EXISTS (SELECT 1 FROM items i WHERE i.client_id = NEW.client_id AND i.item_id <> NEW.item_id AND i.normalized_sku = norm_val)
               OR EXISTS (SELECT 1 FROM packaging_units p WHERE p.client_id = NEW.client_id AND p.item_id <> NEW.item_id AND p.normalized_barcode = norm_val) THEN
                RAISE EXCEPTION 'MDM23_F01_NAMESPACE_COLLISION: ItemBarcode % collides with another item identifier for client %.', norm_val, NEW.client_id;
            END IF;
        END IF;
    ELSIF TG_TABLE_NAME = 'packaging_units' THEN
        norm_val := NEW.normalized_barcode;
        IF norm_val IS NOT NULL AND norm_val <> '' THEN
            PERFORM pg_advisory_xact_lock(hashtextextended('CLIENT_IDENTIFIER:' || replace(NEW.client_id::text, '-', '') || ':' || norm_val, 0::bigint));
            IF EXISTS (SELECT 1 FROM items i WHERE i.client_id = NEW.client_id AND i.item_id <> NEW.item_id AND i.normalized_sku = norm_val)
               OR EXISTS (SELECT 1 FROM item_barcodes b WHERE b.client_id = NEW.client_id AND b.item_id <> NEW.item_id AND b.normalized_barcode_value = norm_val) THEN
                RAISE EXCEPTION 'MDM23_F01_NAMESPACE_COLLISION: PackagingUnit barcode % collides with another item identifier for client %.', norm_val, NEW.client_id;
            END IF;
        END IF;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_items_barcode_namespace ON items;
CREATE TRIGGER trg_items_barcode_namespace
    BEFORE INSERT OR UPDATE OF normalized_sku ON items
    FOR EACH ROW EXECUTE FUNCTION fn_enforce_tenant_barcode_namespace();

DROP TRIGGER IF EXISTS trg_item_barcodes_namespace ON item_barcodes;
CREATE TRIGGER trg_item_barcodes_namespace
    BEFORE INSERT OR UPDATE OF normalized_barcode_value ON item_barcodes
    FOR EACH ROW EXECUTE FUNCTION fn_enforce_tenant_barcode_namespace();

DROP TRIGGER IF EXISTS trg_packaging_units_namespace ON packaging_units;
CREATE TRIGGER trg_packaging_units_namespace
    BEFORE INSERT OR UPDATE OF normalized_barcode ON packaging_units
    FOR EACH ROW EXECUTE FUNCTION fn_enforce_tenant_barcode_namespace();
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DROP TRIGGER IF EXISTS trg_packaging_units_namespace ON packaging_units;
DROP TRIGGER IF EXISTS trg_item_barcodes_namespace ON item_barcodes;
DROP TRIGGER IF EXISTS trg_items_barcode_namespace ON items;
DROP FUNCTION IF EXISTS fn_enforce_tenant_barcode_namespace();
ALTER TABLE stock_on_hand
    DROP CONSTRAINT IF EXISTS ck_stock_on_hand_qa_held_nonneg,
    DROP CONSTRAINT IF EXISTS ck_stock_on_hand_qa_quarantined_nonneg;
");
            migrationBuilder.DropColumn(
                name: "qty_qa_held",
                table: "stock_on_hand");

            migrationBuilder.DropColumn(
                name: "qty_qa_quarantined",
                table: "stock_on_hand");
        }
    }
}
