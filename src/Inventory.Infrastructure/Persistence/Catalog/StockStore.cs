using Inventory.Domain.Catalog;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Persistence.Catalog;

public sealed class StockStore(InventoryDbContext database)
{
    public async Task<IReadOnlyList<RecentStockMovement>> ListRecentAsync(Guid ownerId, CancellationToken token) =>
        await (from movement in database.Set<StockMovement>()
               join product in database.Set<CatalogEntry>()
                   on new { movement.OwnerId, Id = movement.ProductId } equals new { product.OwnerId, product.Id }
               where movement.OwnerId == ownerId && product.Kind == CatalogKind.Product
                   && (movement.Operation == StockOperation.Add || movement.Operation == StockOperation.Remove)
               orderby movement.RecordedAt descending, movement.Id descending
               select new RecentStockMovement(product.Id, product.Name, movement.Quantity - movement.PreviousQuantity,
                   movement.RecordedAt))
            .Take(3)
            .ToListAsync(token);

    public async Task<StockResult> MoveAsync(Guid ownerId, Guid productId, Guid operationId, Guid version,
        StockOperation operation, int amount, CancellationToken token)
    {
        if (await ReadPreviousAsync() is { } previous)
        {
            return Replay(previous);
        }

        var product = await database.Set<CatalogEntry>().SingleOrDefaultAsync(entry =>
            entry.OwnerId == ownerId && entry.Kind == CatalogKind.Product && entry.Id == productId, token);
        if (product is null)
        {
            return StockResult.NotFound;
        }

        if (product.Version != version)
        {
            return await ReadPreviousAsync() is { } recorded ? Replay(recorded) : StockResult.Changed;
        }

        var previousQuantity = product.Quantity;
        var reducesStock = operation == StockOperation.Remove
            || (operation == StockOperation.Adjust && amount < previousQuantity);
        await using var transaction = reducesStock && product.CategoryId.HasValue
            ? await database.Database.BeginTransactionAsync(token)
            : null;
        if (transaction is not null)
        {
            // Hold the category status stable until the movement and balance are committed.
            var categoryIsActive = await database.Database.SqlQuery<bool>($"""
                SELECT is_active AS "Value"
                FROM inventory.categories
                WHERE id = {product.CategoryId!.Value} AND owner_id = {ownerId}
                FOR SHARE
                """).SingleOrDefaultAsync(token);
            if (!categoryIsActive)
            {
                return await ReadPreviousAsync() is { } recorded ? Replay(recorded) : StockResult.BlockedByCategory;
            }
        }

        var result = product.MoveStock(operation, amount);
        if (result != StockResult.Saved)
        {
            return result;
        }

        // One SaveChanges transaction commits the balance and its immutable movement together.
        database.Add(new StockMovement(operationId, product, operation, amount, previousQuantity));
        try
        {
            await database.SaveChangesAsync(token);
            if (transaction is not null)
            {
                await transaction.CommitAsync(token);
            }
            return StockResult.Saved;
        }
        catch (DbUpdateConcurrencyException)
        {
            return await ReadPreviousAsync() is { } recorded ? Replay(recorded) : StockResult.Changed;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: StockMovementConfiguration.PrimaryKey })
        {
            return await ReadPreviousAsync() is { } recorded ? Replay(recorded) : StockResult.OperationIdInUse;
        }

        Task<StockMovement?> ReadPreviousAsync() => database.Set<StockMovement>().AsNoTracking()
            .SingleOrDefaultAsync(movement => movement.OwnerId == ownerId && movement.Id == operationId, token);

        StockResult Replay(StockMovement movement) =>
            movement.ProductId == productId && movement.Operation == operation && movement.Amount == amount
                ? StockResult.Saved : StockResult.OperationIdInUse;
    }
}

public sealed record RecentStockMovement(Guid ProductId, string ProductName, int QuantityChange, DateTimeOffset RecordedAt);
