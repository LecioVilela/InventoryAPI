using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Design;

namespace Inventory.API.Hosting;

public sealed class InventoryDbContextFactory : IDesignTimeDbContextFactory<InventoryDbContext>
{
    public InventoryDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets<InventoryDbContextFactory>(optional: true)
            .AddEnvironmentVariables()
            .Build();

        var useTestDatabase = args.Contains("--inventory-test", StringComparer.Ordinal);
        var connectionName = useTestDatabase ? "InventoryTestMigrations" : "InventoryMigrations";
        var database = useTestDatabase ? "inventory_test" : "inventory_dev";
        return InventoryPersistence.CreateMigrationContext(configuration.GetConnectionString(connectionName), database);
    }
}
