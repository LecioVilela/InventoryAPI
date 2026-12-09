namespace Inventory.Domain.Users;

public sealed class InventoryUser(Guid id, string username, string normalizedEmail, string passwordHash)
{
    public Guid Id { get; private set; } = id;
    public string Username { get; private set; } = username;
    public string NormalizedEmail { get; private set; } = normalizedEmail;
    public string PasswordHash { get; private set; } = passwordHash;
}
