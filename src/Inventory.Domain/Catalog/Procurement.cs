namespace Inventory.Domain.Catalog;

public sealed class ItemPolicy
{
    public Guid OwnerId { get; set; }
    public Guid ProductId { get; set; }
    public Guid Version { get; set; } = Guid.NewGuid();
    public bool Supply { get; set; }
    public string? Sku { get; set; }
    public string? Barcode { get; set; }
    public string Unit { get; set; } = "unit";
    public int Maximum { get; set; }
    public int Safety { get; set; }
    public int LeadDays { get; set; }
    public int MinimumOrder { get; set; }
    public decimal Cost { get; set; }
    public decimal? LastPrice { get; private set; }
    public string Currency { get; set; } = "BRL";
    public string? Location { get; set; }

    public long Suggest(int balance, int? minimum, long pending, decimal daily)
    {
        long reorder = Math.Max(minimum ?? 0, Safety + (long)Math.Ceiling(daily * LeadDays));
        var missing = Math.Max(Maximum, reorder) - balance - pending;
        return balance > reorder || missing <= 0 ? 0 : Math.Max(MinimumOrder, missing);
    }

    public void Receive(int previous, int quantity, decimal price)
    {
        Cost = decimal.Round((previous * Cost + quantity * price) / ((long)previous + quantity), 6);
        LastPrice = price;
        Version = Guid.NewGuid();
    }
}

public sealed class Purchase
{
    public Guid OwnerId { get; set; }
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid GroupId { get; set; }
    public Guid ProductId { get; set; }
    public Guid SupplierId { get; set; }
    public Guid Version { get; private set; } = Guid.NewGuid();
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateOnly? Expected { get; set; }
    public int Requested { get; set; }
    public int Received { get; private set; }
    public decimal Price { get; set; }
    public decimal Freight { get; set; }
    public decimal Discount { get; set; }
    public string Currency { get; set; } = "BRL";
    public string? Notes { get; set; }
    public string State { get; private set; } = "Draft";
    public decimal Total => Requested * Price + Freight - Discount;

    public bool Transition(string next)
    {
        if ((State, next) is not (("Draft", "PendingApproval") or ("PendingApproval", "Approved")
            or ("Approved", "Ordered") or ("Draft" or "PendingApproval" or "Approved" or "Ordered", "Cancelled")))
            return false;
        State = next;
        Version = Guid.NewGuid();
        return true;
    }

    public bool Receive(int quantity)
    {
        if (State is not ("Ordered" or "PartiallyReceived") || quantity <= 0 || quantity > Requested - Received)
            return false;
        Received += quantity;
        State = Received == Requested ? "Received" : "PartiallyReceived";
        Version = Guid.NewGuid();
        return true;
    }
}
