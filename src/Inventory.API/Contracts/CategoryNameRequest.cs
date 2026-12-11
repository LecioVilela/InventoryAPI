using System.ComponentModel.DataAnnotations;
using Inventory.Domain.Categories;

namespace Inventory.API.Contracts;

public sealed class CategoryNameRequest
{
    [Required, StringLength(Category.MaxNameLength, MinimumLength = 1)]
    public string Name { get; init; } = null!;
}
