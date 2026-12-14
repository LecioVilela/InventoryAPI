using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InventoryOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ActorId",
                schema: "inventory",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Currency",
                schema: "inventory",
                table: "stock_movements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Department",
                schema: "inventory",
                table: "stock_movements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                schema: "inventory",
                table: "stock_movements",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "UnitCost",
                schema: "inventory",
                table: "stock_movements",
                type: "numeric",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "inventory_events",
                schema: "inventory",
                columns: table => new
                {
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: false),
                    Action = table.Column<string>(type: "text", nullable: false),
                    Recorded = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Details = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_inventory_events", x => new { x.OwnerId, x.Id });
                });

            migrationBuilder.CreateTable(
                name: "item_policies",
                schema: "inventory",
                columns: table => new
                {
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    Supply = table.Column<bool>(type: "boolean", nullable: false),
                    Sku = table.Column<string>(type: "text", nullable: true),
                    Barcode = table.Column<string>(type: "text", nullable: true),
                    Unit = table.Column<string>(type: "text", nullable: false),
                    Maximum = table.Column<int>(type: "integer", nullable: false),
                    Safety = table.Column<int>(type: "integer", nullable: false),
                    LeadDays = table.Column<int>(type: "integer", nullable: false),
                    MinimumOrder = table.Column<int>(type: "integer", nullable: false),
                    Cost = table.Column<decimal>(type: "numeric", nullable: false),
                    LastPrice = table.Column<decimal>(type: "numeric", nullable: true),
                    Currency = table.Column<string>(type: "text", nullable: false),
                    Location = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_item_policies", x => new { x.OwnerId, x.ProductId });
                    table.CheckConstraint("ck_item_policy", "\"Cost\" >= 0 AND \"Safety\" >= 0 AND \"Maximum\" >= 0 AND \"LeadDays\" >= 0 AND \"MinimumOrder\" >= 0");
                    table.ForeignKey(
                        name: "FK_item_policies_catalog_entries_OwnerId_ProductId",
                        columns: x => new { x.OwnerId, x.ProductId },
                        principalSchema: "inventory",
                        principalTable: "catalog_entries",
                        principalColumns: new[] { "owner_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "memberships",
                schema: "inventory",
                columns: table => new
                {
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Organization = table.Column<string>(type: "text", nullable: false),
                    Role = table.Column<string>(type: "text", nullable: false),
                    Accepted = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_memberships", x => new { x.OwnerId, x.UserId });
                    table.ForeignKey(
                        name: "FK_memberships_users_OwnerId",
                        column: x => x.OwnerId,
                        principalSchema: "inventory",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_memberships_users_UserId",
                        column: x => x.UserId,
                        principalSchema: "inventory",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "purchase_lines",
                schema: "inventory",
                columns: table => new
                {
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Expected = table.Column<DateOnly>(type: "date", nullable: true),
                    Requested = table.Column<int>(type: "integer", nullable: false),
                    Received = table.Column<int>(type: "integer", nullable: false),
                    Price = table.Column<decimal>(type: "numeric", nullable: false),
                    Freight = table.Column<decimal>(type: "numeric", nullable: false),
                    Discount = table.Column<decimal>(type: "numeric", nullable: false),
                    Currency = table.Column<string>(type: "text", nullable: false),
                    Notes = table.Column<string>(type: "text", nullable: true),
                    State = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_purchase_lines", x => new { x.OwnerId, x.Id });
                    table.CheckConstraint("ck_purchase_quantity", "\"Requested\" > 0 AND \"Received\" BETWEEN 0 AND \"Requested\" AND \"Price\" >= 0");
                    table.ForeignKey(
                        name: "FK_purchase_lines_catalog_entries_OwnerId_ProductId",
                        columns: x => new { x.OwnerId, x.ProductId },
                        principalSchema: "inventory",
                        principalTable: "catalog_entries",
                        principalColumns: new[] { "owner_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_purchase_lines_catalog_entries_OwnerId_SupplierId",
                        columns: x => new { x.OwnerId, x.SupplierId },
                        principalSchema: "inventory",
                        principalTable: "catalog_entries",
                        principalColumns: new[] { "owner_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_positions",
                schema: "inventory",
                columns: table => new
                {
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProductId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    Warehouse = table.Column<string>(type: "text", nullable: false),
                    Bin = table.Column<string>(type: "text", nullable: false),
                    Lot = table.Column<string>(type: "text", nullable: false),
                    Manufactured = table.Column<DateOnly>(type: "date", nullable: true),
                    Expires = table.Column<DateOnly>(type: "date", nullable: true),
                    Quantity = table.Column<int>(type: "integer", nullable: false),
                    Reserved = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stock_positions", x => new { x.OwnerId, x.Id });
                    table.CheckConstraint("ck_stock_position", "\"Quantity\" >= 0 AND \"Reserved\" BETWEEN 0 AND \"Quantity\"");
                    table.ForeignKey(
                        name: "FK_stock_positions_catalog_entries_OwnerId_ProductId",
                        columns: x => new { x.OwnerId, x.ProductId },
                        principalSchema: "inventory",
                        principalTable: "catalog_entries",
                        principalColumns: new[] { "owner_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "supplier_profiles",
                schema: "inventory",
                columns: table => new
                {
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplierId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<Guid>(type: "uuid", nullable: false),
                    LegalName = table.Column<string>(type: "text", nullable: true),
                    TaxNumber = table.Column<string>(type: "text", nullable: true),
                    Phone = table.Column<string>(type: "text", nullable: true),
                    Email = table.Column<string>(type: "text", nullable: true),
                    Address = table.Column<string>(type: "text", nullable: true),
                    Contact = table.Column<string>(type: "text", nullable: true),
                    Terms = table.Column<string>(type: "text", nullable: true),
                    LeadDays = table.Column<int>(type: "integer", nullable: false),
                    Rating = table.Column<int>(type: "integer", nullable: false),
                    Notes = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_supplier_profiles", x => new { x.OwnerId, x.SupplierId });
                    table.ForeignKey(
                        name: "FK_supplier_profiles_catalog_entries_OwnerId_SupplierId",
                        columns: x => new { x.OwnerId, x.SupplierId },
                        principalSchema: "inventory",
                        principalTable: "catalog_entries",
                        principalColumns: new[] { "owner_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_inventory_events_OwnerId_Recorded",
                schema: "inventory",
                table: "inventory_events",
                columns: new[] { "OwnerId", "Recorded" });

            migrationBuilder.CreateIndex(
                name: "IX_item_policies_OwnerId_Barcode",
                schema: "inventory",
                table: "item_policies",
                columns: new[] { "OwnerId", "Barcode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_item_policies_OwnerId_Sku",
                schema: "inventory",
                table: "item_policies",
                columns: new[] { "OwnerId", "Sku" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_memberships_UserId",
                schema: "inventory",
                table: "memberships",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_purchase_lines_OwnerId_GroupId",
                schema: "inventory",
                table: "purchase_lines",
                columns: new[] { "OwnerId", "GroupId" });

            migrationBuilder.CreateIndex(
                name: "IX_purchase_lines_OwnerId_ProductId",
                schema: "inventory",
                table: "purchase_lines",
                columns: new[] { "OwnerId", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_purchase_lines_OwnerId_SupplierId",
                schema: "inventory",
                table: "purchase_lines",
                columns: new[] { "OwnerId", "SupplierId" });

            migrationBuilder.CreateIndex(
                name: "IX_stock_positions_OwnerId_ProductId_Warehouse_Bin_Lot",
                schema: "inventory",
                table: "stock_positions",
                columns: new[] { "OwnerId", "ProductId", "Warehouse", "Bin", "Lot" },
                unique: true);
            migrationBuilder.Sql("""
                DO $inventory$
                DECLARE
                    runtime_role text := CASE current_database()
                        WHEN 'inventory_dev' THEN 'inventory_app'
                        WHEN 'inventory_test' THEN 'inventory_test_app'
                    END;
                BEGIN
                    IF runtime_role IS NOT NULL THEN
                        EXECUTE format('GRANT SELECT, INSERT ON inventory.inventory_events TO %I', runtime_role);
                        EXECUTE format('GRANT SELECT, INSERT, UPDATE ON inventory.item_policies, inventory.memberships,
                            inventory.purchase_lines, inventory.stock_positions, inventory.supplier_profiles TO %I', runtime_role);
                    END IF;
                END;
                $inventory$;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder) =>
            throw new NotSupportedException("Inventory history must be preserved.");
    }
}
