using System.Text.RegularExpressions;

namespace Inventory.Domain.Users;

public sealed partial class InventoryUser(Guid id, string username, string normalizedEmail, string passwordHash)
{
    public const int MaxUsernameLength = 80;

    public Guid Id { get; private set; } = id;
    public string Username { get; private set; } = username;
    public string NormalizedEmail { get; private set; } = normalizedEmail;
    public string PasswordHash { get; private set; } = passwordHash;

    // Accounts created before the letters-only rule stay loadable, so only new registrations are validated.
    public static InventoryUser Create(Guid id, string? username, string normalizedEmail, string passwordHash) =>
        IsValidUsername(username)
            ? new(id, username!, normalizedEmail, passwordHash)
            : throw new ArgumentException("The username is invalid.", nameof(username));

    public static bool IsValidUsername(string? username) =>
        username is { Length: > 0 and <= MaxUsernameLength } && UsernamePattern().IsMatch(username);

    [GeneratedRegex(@"\A[A-Za-z]+( [A-Za-z]+)*\z")]
    private static partial Regex UsernamePattern();
}
