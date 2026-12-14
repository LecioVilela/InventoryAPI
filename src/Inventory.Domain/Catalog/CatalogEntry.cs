namespace Inventory.Domain.Catalog;

public enum CatalogKind
{
    Product = 1,
    Supplier = 2
}

public sealed class CatalogEntry
{
    public const int MaxTextLength = 80;

    private CatalogEntry()
    {
    }

    public CatalogEntry(Guid ownerId, CatalogKind kind, string name, string? presentation, Guid? categoryId)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(ownerId, Guid.Empty);
        Id = Guid.CreateVersion7();
        OwnerId = ownerId;
        Kind = kind;
        IsActive = true;
        Edit(name, presentation, categoryId);
    }

    public Guid Id { get; private set; }
    public Guid OwnerId { get; private set; }
    public CatalogKind Kind { get; private set; }
    public string Name { get; private set; } = null!;
    public string NormalizedName { get; private set; } = null!;
    public string? Presentation { get; private set; }
    public Guid? CategoryId { get; private set; }
    public bool IsActive { get; private set; }
    public Guid Version { get; private set; }
    public int Quantity { get; private set; }
    public int? MinimumQuantity { get; private set; }
    public Guid? SupplierId { get; private set; }

    public static bool IsValidText(string? value) =>
        value is { Length: <= MaxTextLength } && !string.IsNullOrWhiteSpace(value) && !value.Contains('\0');

    public void Edit(string name, string? presentation, Guid? categoryId)
    {
        if (!IsValidText(name) || (presentation is not null && !IsValidText(presentation))
            || (Kind == CatalogKind.Supplier && (presentation is not null || categoryId is not null)))
        {
            throw new ArgumentException("The catalog details are invalid.");
        }

        Name = name.Trim();
        NormalizedName = Name.ToUpperInvariant();
        Presentation = presentation?.Trim();
        CategoryId = categoryId;
        Version = Guid.NewGuid();
    }

    public void SetStatus(bool isActive)
    {
        IsActive = isActive;
        Version = Guid.NewGuid();
    }

    public void SetProductDetails(int? minimumQuantity, Guid? supplierId)
    {
        if (Kind != CatalogKind.Product || minimumQuantity < 0 || supplierId == Guid.Empty)
        {
            throw new ArgumentException("The product details are invalid.");
        }

        MinimumQuantity = minimumQuantity;
        SupplierId = supplierId;
        Version = Guid.NewGuid();
    }

    public StockResult MoveStock(StockOperation operation, int amount)
    {
        if (Kind != CatalogKind.Product || amount < 0
            || (amount == 0 && operation != StockOperation.Adjust))
        {
            return StockResult.InvalidQuantity;
        }

        if (!IsActive && (operation == StockOperation.Remove
            || (operation == StockOperation.Adjust && amount < Quantity)))
        {
            return StockResult.Blocked;
        }

        long next = operation switch
        {
            StockOperation.Add => (long)Quantity + amount,
            StockOperation.Remove => (long)Quantity - amount,
            StockOperation.Adjust => amount,
            _ => (long)int.MaxValue + 1
        };
        if (next < 0)
        {
            return StockResult.InsufficientStock;
        }
        if (next > int.MaxValue)
        {
            return StockResult.InvalidQuantity;
        }

        Quantity = (int)next;
        Version = Guid.NewGuid();
        return StockResult.Saved;
    }
}
