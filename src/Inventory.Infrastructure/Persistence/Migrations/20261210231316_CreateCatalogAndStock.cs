using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreateCatalogAndStock : Migration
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

            migrationBuilder.CreateTable(
                name: "catalog_entries",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false, collation: "C"),
                    presentation = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_catalog_entries", x => x.id);
                    table.CheckConstraint("ck_catalog_entries_kind", "kind = 1 OR (kind = 2 AND category_id IS NULL AND presentation IS NULL AND quantity = 0)");
                    table.CheckConstraint("ck_catalog_entries_quantity", "quantity >= 0");
                    table.ForeignKey(
                        name: "FK_catalog_entries_categories_category_id",
                        column: x => x.category_id,
                        principalSchema: "inventory",
                        principalTable: "categories",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_catalog_entries_users_owner_id",
                        column: x => x.owner_id,
                        principalSchema: "inventory",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_movements",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation = table.Column<int>(type: "integer", nullable: false),
                    amount = table.Column<int>(type: "integer", nullable: false),
                    previous_quantity = table.Column<int>(type: "integer", nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_movements", x => new { x.owner_id, x.id });
                    table.CheckConstraint("ck_stock_movement_quantities", "amount >= 0 AND previous_quantity >= 0 AND quantity >= 0 AND operation BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_stock_movements_catalog_entries_product_id",
                        column: x => x.product_id,
                        principalSchema: "inventory",
                        principalTable: "catalog_entries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_catalog_entries_category_id",
                schema: "inventory",
                table: "catalog_entries",
                column: "category_id");

            migrationBuilder.CreateIndex(
                name: "ux_catalog_owner_kind_name",
                schema: "inventory",
                table: "catalog_entries",
                columns: new[] { "owner_id", "kind", "normalized_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stock_movements_product_id",
                schema: "inventory",
                table: "stock_movements",
                column: "product_id");
            migrationBuilder.Sql("""
                DO $inventory$
                DECLARE
                    runtime_role text := CASE current_database()
                        WHEN 'inventory_dev' THEN 'inventory_app'
                        WHEN 'inventory_test' THEN 'inventory_test_app'
                    END;
                BEGIN
                    REVOKE ALL ON inventory.catalog_entries, inventory.stock_movements FROM PUBLIC;
                    EXECUTE format(
                        'GRANT SELECT, INSERT, UPDATE (name, normalized_name, presentation, category_id, is_active, version, quantity)
                         ON inventory.catalog_entries TO %I', runtime_role);
                    EXECUTE format('GRANT SELECT, INSERT ON inventory.stock_movements TO %I', runtime_role);
                END;
                $inventory$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("This migration stores catalog and movement data and cannot be reverted automatically.");
        }
    }
}
