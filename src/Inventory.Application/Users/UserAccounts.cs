using Inventory.Domain.Users;

namespace Inventory.Application.Users;

public sealed class UserAccounts(IUserStore users, IUserPasswords passwords)
{
    public async Task RegisterAsync(string username, string email, string password, CancellationToken cancellationToken)
    {
        var userId = Guid.CreateVersion7();
        var hash = passwords.Hash(password);
        var user = InventoryUser.Create(userId, username.Trim(), NormalizeEmail(email), hash);
        await users.InsertIfNewAsync(user, cancellationToken);
    }

    public async Task<Guid?> AuthenticateAsync(string email, string password, CancellationToken cancellationToken)
    {
        var user = await users.FindByEmailAsync(NormalizeEmail(email), cancellationToken);
        var verification = passwords.Verify(user?.PasswordHash, password);
        if (user is null || verification == PasswordVerification.Invalid)
        {
            return null;
        }

        if (verification == PasswordVerification.RehashNeeded)
        {
            await users.TryReplaceHashAsync(user.Id, user.PasswordHash, passwords.Hash(password), cancellationToken);
        }

        return user.Id;
    }

    public static string NormalizeEmail(string email) => email.Trim().ToUpperInvariant();

    public async Task<string?> GetUserNameAsync(Guid id, CancellationToken cancellationToken) =>
        (await users.FindByIdAsync(id, cancellationToken))?.Username;
}

public interface IUserStore
{
    Task InsertIfNewAsync(InventoryUser user, CancellationToken cancellationToken);
    Task<InventoryUser?> FindByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<InventoryUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken);
    Task TryReplaceHashAsync(Guid id, string currentHash, string replacementHash, CancellationToken cancellationToken);
}

public interface IUserPasswords
{
    string Hash(string password);
    PasswordVerification Verify(string? passwordHash, string password);
}

public enum PasswordVerification
{
    Invalid,
    Valid,
    RehashNeeded
}
