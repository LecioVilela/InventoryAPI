using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Inventory.API.Contracts;

public sealed record CatalogRequest([Required] string Name, string? Presentation, Guid? CategoryId)
{
    public string? Barcode { get; init; }

    private int? _minimumQuantity;
    private Guid? _supplierId;

    public int? MinimumQuantity
    {
        get => _minimumQuantity;
        init
        {
            _minimumQuantity = value;
            HasMinimumQuantity = true;
        }
    }

    public Guid? SupplierId
    {
        get => _supplierId;
        init
        {
            _supplierId = value;
            HasSupplierId = true;
        }
    }

    [JsonIgnore]
    public bool HasMinimumQuantity { get; private set; }

    [JsonIgnore]
    public bool HasSupplierId { get; private set; }
}
