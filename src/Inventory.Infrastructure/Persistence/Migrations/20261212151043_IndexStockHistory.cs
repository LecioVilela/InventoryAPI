using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IndexStockHistory : Migration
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
            migrationBuilder.CreateIndex(
                name: "IX_stock_movements_owner_id_recorded_at_id",
                schema: "inventory",
                table: "stock_movements",
                columns: new[] { "owner_id", "recorded_at", "id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_stock_movements_owner_id_recorded_at_id",
                schema: "inventory",
                table: "stock_movements");
        }
    }
}
