using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

public sealed class LocalMigrationTests
{
    [Test]
    public void ReviewedMigrationsCoverTheCurrentModelAndAnExistingCatalog()
    {
        using var context = InventoryPersistence.CreateMigrationContext(null);
        var ids = context.Database.GetMigrations().ToArray();
        Assert.That(context.Database.HasPendingModelChanges(), Is.False);
        LocalMigrations.ValidateHistory(ids, []);
        LocalMigrations.ValidateHistory(ids, ids.Take(3));
        LocalMigrations.ValidateHistory(ids, ids);
    }

    [Test]
    public void DivergingHistoryAndUnreviewedChangesStopTheBatch()
    {
        using var context = InventoryPersistence.CreateMigrationContext(null);
        var ids = context.Database.GetMigrations().ToArray();
        Assert.Throws<InvalidOperationException>(() => LocalMigrations.ValidateHistory(ids, ids.Skip(1)));
        Assert.Throws<InvalidOperationException>(() => LocalMigrations.ValidateHistory(ids, ids.Append("unknown")));
        Assert.Throws<InvalidOperationException>(() => LocalMigrations.ValidateHistory(ids.Append("new"), ids.Take(3)));
    }

    [TestCase("inventory_dev", "other.example", "inventory_migrator")]
    [TestCase("inventory_dev", "127.0.0.1", "inventory_app")]
    [TestCase("inventory_test", "127.0.0.1", "inventory_test_migrator")]
    public void RejectsMismatchedTargetsBeforeConnecting(string database, string host, string role)
    {
        const string runtime = "Host=127.0.0.1;Database=inventory_dev;Username=inventory_app";
        var migrator = $"Host={host};Database={database};Username={role}";
        Assert.ThrowsAsync<InvalidOperationException>(() =>
            LocalMigrations.ApplyAsync(database, runtime, migrator, CancellationToken.None));
    }
}
