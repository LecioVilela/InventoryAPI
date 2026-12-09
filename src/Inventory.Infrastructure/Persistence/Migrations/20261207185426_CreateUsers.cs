using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreateUsers : Migration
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

            migrationBuilder.EnsureSchema(
                name: "inventory");

            migrationBuilder.CreateTable(
                name: "users",
                schema: "inventory",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    username = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    normalized_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false, collation: "C"),
                    password_hash = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ux_users_normalized_email",
                schema: "inventory",
                table: "users",
                column: "normalized_email",
                unique: true);

            migrationBuilder.Sql("""
                DO $inventory$
                DECLARE
                    runtime_role text := CASE current_database()
                        WHEN 'inventory_dev' THEN 'inventory_app'
                        WHEN 'inventory_test' THEN 'inventory_test_app'
                    END;
                BEGIN
                    REVOKE ALL ON TABLE inventory.users FROM PUBLIC;
                    EXECUTE format('GRANT SELECT, INSERT, UPDATE (password_hash) ON TABLE inventory.users TO %I', runtime_role);
                END;
                $inventory$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("This migration stores user credentials and cannot be reverted automatically.");
        }
    }
}
