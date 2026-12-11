using System.ComponentModel.DataAnnotations;

namespace Inventory.API.Contracts;

public sealed record CatalogRequest([Required] string Name, string? Presentation, Guid? CategoryId);
