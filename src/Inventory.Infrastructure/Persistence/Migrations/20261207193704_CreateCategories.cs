using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreateCategories : Migration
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
                name: "categories",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false, collation: "C"),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_categories", x => x.id);
                    table.ForeignKey(
                        name: "fk_categories_users_owner_id",
                        column: x => x.owner_id,
                        principalSchema: "inventory",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_categories_owner_normalized_name",
                schema: "inventory",
                table: "categories",
                columns: new[] { "owner_id", "normalized_name" },
                unique: true);

            migrationBuilder.Sql("""
                DO $inventory$
                DECLARE
                    runtime_role text := CASE current_database()
                        WHEN 'inventory_dev' THEN 'inventory_app'
                        WHEN 'inventory_test' THEN 'inventory_test_app'
                    END;
                BEGIN
                    REVOKE ALL ON TABLE inventory.categories FROM PUBLIC;
                    EXECUTE format(
                        'GRANT SELECT (id, owner_id, name, normalized_name, is_active, version),
                               INSERT (id, owner_id, name, normalized_name, is_active, version),
                               UPDATE (name, normalized_name, is_active, version)
                         ON TABLE inventory.categories TO %I', runtime_role);
                END;
                $inventory$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("This migration stores categories and cannot be reverted automatically.");
        }
    }
}
