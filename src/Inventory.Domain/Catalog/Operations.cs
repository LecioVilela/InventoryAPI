namespace Inventory.Domain.Catalog;

public sealed class SupplierProfile
{
    public Guid OwnerId { get; set; }
    public Guid SupplierId { get; set; }
    public Guid Version { get; set; }
    public string? LegalName { get; set; }
    public string? TaxNumber { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Address { get; set; }
    public string? Contact { get; set; }
    public string? Terms { get; set; }
    public int LeadDays { get; set; }
    public int Rating { get; set; }
    public string? Notes { get; set; }
}

public sealed class InventoryEvent
{
    public Guid OwnerId { get; set; }
    public Guid Id { get; set; }
    public Guid ActorId { get; set; }
    public Guid TargetId { get; set; }
    public string Action { get; set; } = "";
    public DateTimeOffset Recorded { get; set; } = DateTimeOffset.UtcNow;
    public string Details { get; set; } = "";
}

public sealed class Membership
{
    public Guid OwnerId { get; set; }
    public Guid UserId { get; set; }
    public string Organization { get; set; } = "";
    public string Role { get; set; } = "";
    public bool Accepted { get; set; }
    public Guid Version { get; set; }
}

public sealed class StockPosition
{
    public Guid OwnerId { get; set; }
    public Guid ProductId { get; set; }
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid Version { get; set; }
    public string Warehouse { get; set; } = "";
    public string Bin { get; set; } = "";
    public string Lot { get; set; } = "";
    public DateOnly? Manufactured { get; set; }
    public DateOnly? Expires { get; set; }
    public int Quantity { get; set; }
    public int Reserved { get; set; }
}
