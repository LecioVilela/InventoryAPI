using System.ComponentModel.DataAnnotations;

namespace Inventory.API.Contracts;

public sealed class RegistrationRequest
{
    public Guid? UserId { get; init; }

    [Required, StringLength(80, MinimumLength = 1)]
    public string Username { get; init; } = null!;

    [Required, StringLength(254, MinimumLength = 1)]
    public string Email { get; init; } = null!;

    [Required, StringLength(128, MinimumLength = 12), DataType(DataType.Password)]
    public string Password { get; init; } = null!;
}
