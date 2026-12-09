using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

public sealed class PersistenceConfigurationTests
{
    [TestCase("inventory_dev", "127.0.0.1", 5432, "inventory_dev", "inventory_app", true)]
    [TestCase("inventory_dev", "127.0.0.1", 5432, "inventory_test", "inventory_test_app", false)]
    [TestCase("inventory_dev", "other.example", 5432, "inventory_dev", "inventory_app", false)]
    [TestCase("inventory_dev", "127.0.0.1,other.example", 5432, "inventory_dev", "inventory_app", false)]
    [TestCase("inventory_dev", "127.0.0.1", 5433, "inventory_dev", "inventory_app", false)]
    [TestCase(null, "127.0.0.1", 5432, "inventory_test", "inventory_test_app", true)]
    public void Required_runtime_database_limits_the_configured_connection(
        string? requiredDatabase, string host, int port, string database, string role, bool accepted)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Inventory:RequiredRuntimeDatabase"] = requiredDatabase,
                ["ConnectionStrings:Inventory"] = $"Host={host};Port={port};Database={database};Username={role}"
            }).Build();

        using var provider = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddInventoryPersistence()
            .BuildServiceProvider();
        using var scope = provider.CreateScope();

        if (accepted)
        {
            var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            Assert.That(context.Database.GetDbConnection().Database, Is.EqualTo(database));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(
                () => scope.ServiceProvider.GetRequiredService<InventoryDbContext>());
        }
    }
}
