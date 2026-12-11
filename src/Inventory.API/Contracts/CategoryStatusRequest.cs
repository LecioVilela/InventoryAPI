namespace Inventory.API.Contracts;

public sealed class CategoryStatusRequest
{
    public required bool IsActive { get; init; }
}
