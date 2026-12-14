using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

public static class LocalMigrations
{
    // Review the entire Up migration, including SQL and grants, before adding its immutable ID.
    private static readonly HashSet<string> Reviewed = new(StringComparer.Ordinal)
    {
        "20261207185426_CreateUsers",
        "20261207193704_CreateCategories",
        "20261210231316_CreateCatalogAndStock",
        "20261212150423_AddProductDetails",
        "20261212151043_IndexStockHistory",
        "20261212224721_InventoryOperations"
    };

    public static void ValidateHistory(IEnumerable<string> migrations, IEnumerable<string> applied)
    {
        var known = migrations.Order(StringComparer.Ordinal).ToArray();
        var history = applied.Order(StringComparer.Ordinal).ToArray();
        if (!known.Take(history.Length).SequenceEqual(history))
        {
            throw new InvalidOperationException("Migration history diverges from this build. Check the database and branch.");
        }

        foreach (var id in known.Skip(history.Length))
        {
            if (!Reviewed.Contains(id))
            {
                throw new InvalidOperationException($"Migration {id} requires review before local application. See docs/postgresql.md.");
            }
        }
    }

    public static async Task ApplyAsync(string database, string? runtime, string? migrator, CancellationToken token)
    {
        if (database is not ("inventory_dev" or "inventory_test"))
        {
            throw new InvalidOperationException("Automatic migrations require a local Inventory database.");
        }

        InventoryPersistence.ValidateLocalConnections(database, runtime, migrator);
        await using var context = InventoryPersistence.CreateMigrationContext(migrator, database);
        if (context.Database.HasPendingModelChanges())
        {
            throw new InvalidOperationException("The model has changes without a migration. See docs/postgresql.md.");
        }

        await context.Database.OpenConnectionAsync(token);
        var known = context.Database.GetMigrations().ToArray();
        var applied = (await context.Database.GetAppliedMigrationsAsync(token)).ToArray();
        ValidateHistory(known, applied);
        if (known.Length == applied.Length) return;

        await context.Database.MigrateAsync(token);
        if ((await context.Database.GetPendingMigrationsAsync(token)).Any())
        {
            throw new InvalidOperationException($"Migrations are still pending on {database}.");
        }
    }
}
