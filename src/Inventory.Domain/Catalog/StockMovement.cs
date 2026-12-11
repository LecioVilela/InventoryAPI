namespace Inventory.Domain.Catalog;

public enum StockOperation
{
    Add = 1,
    Remove = 2,
    Adjust = 3
}

public enum StockResult
{
    Saved,
    NotFound,
    Changed,
    Blocked,
    InsufficientStock,
    InvalidQuantity,
    OperationIdInUse,
    BlockedByCategory
}

public sealed class StockMovement
{
    private StockMovement()
    {
    }

    public StockMovement(Guid id, CatalogEntry product, StockOperation operation, int amount, int previousQuantity)
    {
        Id = id;
        OwnerId = product.OwnerId;
        ProductId = product.Id;
        Operation = operation;
        Amount = amount;
        PreviousQuantity = previousQuantity;
        Quantity = product.Quantity;
        RecordedAt = DateTimeOffset.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid OwnerId { get; private set; }
    public Guid ProductId { get; private set; }
    public StockOperation Operation { get; private set; }
    public int Amount { get; private set; }
    public int PreviousQuantity { get; private set; }
    public int Quantity { get; private set; }
    public DateTimeOffset RecordedAt { get; private set; }
}
