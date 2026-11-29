using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Warehouse3PL.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MDM2_2_R01_R03_AuthorizationLifecycleAndConstraints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
DO $$
DECLARE
    bad_addr_count integer;
    bad_sup_count integer;
BEGIN
    SELECT COUNT(*) INTO bad_addr_count
    FROM customer_addresses ca
    JOIN customers c ON c.customer_id = ca.customer_id
    WHERE ca.client_id <> c.client_id;
    IF bad_addr_count > 0 THEN
        RAISE EXCEPTION 'MDM22-R01 preflight failed: % customer_addresses row(s) reference a customer belonging to another tenant.', bad_addr_count;
    END IF;

    SELECT COUNT(*) INTO bad_sup_count
    FROM supplier_contacts sc
    JOIN suppliers s ON s.supplier_id = sc.supplier_id
    WHERE sc.client_id <> s.client_id;
    IF bad_sup_count > 0 THEN
        RAISE EXCEPTION 'MDM22-R01 preflight failed: % supplier_contacts row(s) reference a supplier belonging to another tenant.', bad_sup_count;
    END IF;
END $$;
");

            migrationBuilder.DropForeignKey(
                name: "fk_customer_addresses_customers_customer_id",
                table: "customer_addresses");

            migrationBuilder.DropForeignKey(
                name: "fk_supplier_contacts_suppliers_supplier_id",
                table: "supplier_contacts");

            migrationBuilder.DropIndex(
                name: "ix_supplier_contacts_supplier_id",
                table: "supplier_contacts");

            migrationBuilder.DropIndex(
                name: "ix_customer_addresses_customer_id",
                table: "customer_addresses");

            migrationBuilder.AddUniqueConstraint(
                name: "ak_suppliers_client_id_supplier_id",
                table: "suppliers",
                columns: new[] { "client_id", "supplier_id" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_customers_client_id_id",
                table: "customers",
                columns: new[] { "client_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ux_suppliers_client_supplier_id",
                table: "suppliers",
                columns: new[] { "client_id", "supplier_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_customers_client_customer_id",
                table: "customers",
                columns: new[] { "client_id", "customer_id" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_customer_addresses_customers_client_id_customer_id",
                table: "customer_addresses",
                columns: new[] { "client_id", "customer_id" },
                principalTable: "customers",
                principalColumns: new[] { "client_id", "customer_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_supplier_contacts_suppliers_client_id_supplier_id",
                table: "supplier_contacts",
                columns: new[] { "client_id", "supplier_id" },
                principalTable: "suppliers",
                principalColumns: new[] { "client_id", "supplier_id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_customer_addresses_customers_client_id_customer_id",
                table: "customer_addresses");

            migrationBuilder.DropForeignKey(
                name: "fk_supplier_contacts_suppliers_client_id_supplier_id",
                table: "supplier_contacts");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_suppliers_client_id_supplier_id",
                table: "suppliers");

            migrationBuilder.DropIndex(
                name: "ux_suppliers_client_supplier_id",
                table: "suppliers");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_customers_client_id_id",
                table: "customers");

            migrationBuilder.DropIndex(
                name: "ux_customers_client_customer_id",
                table: "customers");

            migrationBuilder.CreateIndex(
                name: "ix_supplier_contacts_supplier_id",
                table: "supplier_contacts",
                column: "supplier_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_addresses_customer_id",
                table: "customer_addresses",
                column: "customer_id");

            migrationBuilder.AddForeignKey(
                name: "fk_customer_addresses_customers_customer_id",
                table: "customer_addresses",
                column: "customer_id",
                principalTable: "customers",
                principalColumn: "customer_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_supplier_contacts_suppliers_supplier_id",
                table: "supplier_contacts",
                column: "supplier_id",
                principalTable: "suppliers",
                principalColumn: "supplier_id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
