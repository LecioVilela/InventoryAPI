using Inventory.Domain.Catalog;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Persistence.Catalog;

public sealed class StockStore(InventoryDbContext database)
{
    private const int HistoryPageSize = 20;

    public async Task<StockMovementPage> ListMovementsAsync(Guid ownerId, DateTimeOffset? before, Guid? beforeId,
        Guid? productId, CancellationToken token)
    {
        var query = from movement in database.Set<StockMovement>()
                    join product in database.Set<CatalogEntry>()
                        on new { movement.OwnerId, Id = movement.ProductId } equals new { product.OwnerId, product.Id }
                    where movement.OwnerId == ownerId && product.Kind == CatalogKind.Product
                    select new { Movement = movement, ProductName = product.Name };
        if (productId is Guid selectedProduct)
        {
            query = query.Where(row => row.Movement.ProductId == selectedProduct);
        }
        if (before is { } time && beforeId is { } id)
        {
            var utcTime = time.ToUniversalTime();
            query = query.Where(row => row.Movement.RecordedAt < utcTime
                || (row.Movement.RecordedAt == utcTime && row.Movement.Id.CompareTo(id) < 0));
        }

        var rows = await query.OrderByDescending(row => row.Movement.RecordedAt)
            .ThenByDescending(row => row.Movement.Id)
            .Select(row => new
            {
                row.Movement.Id, row.Movement.ProductId, row.ProductName, row.Movement.Operation,
                row.Movement.Amount, row.Movement.PreviousQuantity, row.Movement.Quantity, row.Movement.RecordedAt, row.Movement.Reason, row.Movement.Department, row.Movement.ActorId
            }).Take(HistoryPageSize + 1).ToListAsync(token);
        var items = rows.Take(HistoryPageSize).Select(row => new StockMovementItem(
            row.Id, row.ProductId, row.ProductName, row.Operation.ToString(), row.Amount,
            row.PreviousQuantity, row.Quantity, row.RecordedAt, row.Reason, row.Department, row.ActorId)).ToArray();
        var last = rows.Count > HistoryPageSize ? items[^1] : null;
        return new StockMovementPage(items, last?.RecordedAt, last?.Id);
    }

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
        StockOperation operation, int amount, CancellationToken token, string? reason = null, string? department = null, Guid? actor = null,string? purpose = null)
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

        if (reducesStock)
        {
            var allocated = await database.Set<StockPosition>().Where(x => x.OwnerId == ownerId && x.ProductId == productId)
                .SumAsync(x => (long)x.Quantity, token);
            if (allocated > (operation == StockOperation.Remove ? previousQuantity - amount : amount))
                return StockResult.InsufficientStock;
        }
        var policy = await database.Set<ItemPolicy>().FindAsync([ownerId, productId], token);
        var result = product.MoveStock(operation, amount);
        if (result != StockResult.Saved)
        {
            return result;
        }

        // One SaveChanges transaction commits the balance and its immutable movement together.
        database.Add(new InventoryEvent { OwnerId = ownerId, Id = operationId, ActorId = actor ?? ownerId,
            TargetId = productId, Action = purpose ?? (department != null && operation == StockOperation.Remove ? "Consume" : operation.ToString()),
            Details = System.Text.Json.JsonSerializer.Serialize(new { operation,amount,reason,department }) });
        database.Add(new StockMovement(operationId, product, operation, amount, previousQuantity, reason, department, policy?.Cost, policy?.Currency, actor));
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
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: StockMovementConfiguration.PrimaryKey or "PK_inventory_events" })
        {
            return await ReadPreviousAsync() is { } recorded ? Replay(recorded) : StockResult.OperationIdInUse;
        }

        Task<StockMovement?> ReadPreviousAsync() => database.Set<StockMovement>().AsNoTracking()
            .SingleOrDefaultAsync(movement => movement.OwnerId == ownerId && movement.Id == operationId, token);

        StockResult Replay(StockMovement movement) =>
            movement.ProductId == productId && movement.Operation == operation && movement.Amount == amount && (movement.ActorId ?? ownerId) == (actor ?? ownerId) && movement.Reason == reason && movement.Department == department
                ? StockResult.Saved : StockResult.OperationIdInUse;
    }
}

public sealed record RecentStockMovement(Guid ProductId, string ProductName, int QuantityChange, DateTimeOffset RecordedAt);
public sealed record StockMovementItem(Guid Id, Guid ProductId, string ProductName, string Operation, int Amount,
    int PreviousQuantity, int Quantity, DateTimeOffset RecordedAt, string? Reason, string? Department, Guid? ActorId);
public sealed record StockMovementPage(IReadOnlyList<StockMovementItem> Items, DateTimeOffset? NextRecordedAt, Guid? NextId);
