using System.ComponentModel.DataAnnotations;

namespace Inventory.API.Contracts;

public sealed class LoginRequest
{
    [Required, StringLength(254, MinimumLength = 1)]
    public string Email { get; init; } = null!;

    [Required, StringLength(128, MinimumLength = 1), DataType(DataType.Password)]
    public string Password { get; init; } = null!;
}
