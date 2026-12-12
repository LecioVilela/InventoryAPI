using Inventory.Infrastructure.Persistence;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[SetUpFixture]
public sealed class PostgresSetup
{
    [OneTimeSetUp]
    public async Task ApplyTestMigrations()
    {
        if (Environment.GetEnvironmentVariable("INVENTORY_POSTGRES_TESTS") != "1") return;

        var runtime = PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app");
        var migrator = PostgresIntegrationTests.GetTestConnection("InventoryTestMigrations", "inventory_test_migrator");
        await LocalMigrations.ApplyAsync("inventory_test", runtime, migrator, CancellationToken.None);
    }
}
