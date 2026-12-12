using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProductDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $inventory$
                BEGIN
                    IF NOT ((current_database() = 'inventory_dev' AND current_user = 'inventory_migrator')
                         OR (current_database() = 'inventory_test' AND current_user = 'inventory_test_migrator')) THEN
                        RAISE EXCEPTION 'Use the dedicated InventoryAPI migration role for the target database.';
                    END IF;
                END;
                $inventory$;
                """);
            migrationBuilder.AddColumn<int>(
                name: "minimum_quantity",
                schema: "inventory",
                table: "catalog_entries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "supplier_id",
                schema: "inventory",
                table: "catalog_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_catalog_entries_owner_id_id",
                schema: "inventory",
                table: "catalog_entries",
                columns: new[] { "owner_id", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_catalog_entries_owner_id_supplier_id",
                schema: "inventory",
                table: "catalog_entries",
                columns: new[] { "owner_id", "supplier_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_catalog_entries_product_details",
                schema: "inventory",
                table: "catalog_entries",
                sql: "(minimum_quantity IS NULL OR minimum_quantity >= 0) AND (kind = 1 OR (minimum_quantity IS NULL AND supplier_id IS NULL))");

            migrationBuilder.AddForeignKey(
                name: "FK_catalog_entries_catalog_entries_owner_id_supplier_id",
                schema: "inventory",
                table: "catalog_entries",
                columns: new[] { "owner_id", "supplier_id" },
                principalSchema: "inventory",
                principalTable: "catalog_entries",
                principalColumns: new[] { "owner_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
                DO $inventory$
                DECLARE
                    runtime_role text := CASE current_database()
                        WHEN 'inventory_dev' THEN 'inventory_app'
                        WHEN 'inventory_test' THEN 'inventory_test_app'
                    END;
                BEGIN
                    EXECUTE format('GRANT UPDATE (minimum_quantity, supplier_id) ON inventory.catalog_entries TO %I', runtime_role);
                END;
                $inventory$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("This migration stores product details and cannot be reverted automatically.");
        }
    }
}
