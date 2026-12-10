using Inventory.Application.Users;
using Inventory.Domain.Users;
using NUnit.Framework;

namespace Inventory.UnitTests;

[TestFixture]
public sealed class UserAccountsTests
{
    [Test]
    public void Login_email_is_normalized_without_using_the_current_culture()
    {
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("tr-TR");
            Assert.That(UserAccounts.NormalizeEmail("  inventory@example.test "), Is.EqualTo("INVENTORY@EXAMPLE.TEST"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }

    [Test]
    public async Task Login_rehashes_with_a_compare_and_swap_and_keeps_the_user_identifier()
    {
        var user = new InventoryUser(Guid.NewGuid(), "demo", "USER@EXAMPLE.TEST", "old-hash");
        var store = new UserStore(user);
        var passwords = new TestPasswords(PasswordVerification.RehashNeeded);
        using var cancellation = new CancellationTokenSource();

        var result = await new UserAccounts(store, passwords)
            .AuthenticateAsync("user@example.test", "sample", cancellation.Token);

        Assert.That(result, Is.EqualTo(user.Id));
        Assert.That(store.Replacement, Is.EqualTo((user.Id, "old-hash", "new-hash", cancellation.Token)));
    }

    [Test]
    public async Task Unknown_user_exercises_password_verification_and_cannot_authenticate()
    {
        var passwords = new TestPasswords(PasswordVerification.Valid);
        var result = await new UserAccounts(new UserStore(null), passwords)
            .AuthenticateAsync("unknown@example.test", "sample", CancellationToken.None);

        Assert.That(result, Is.Null);
        Assert.That(passwords.DummyVerificationCalled, Is.True);
    }

    [Test]
    public async Task User_name_is_looked_up_by_identifier_and_missing_users_have_none()
    {
        var user = new InventoryUser(Guid.NewGuid(), "Ana Silva", "USER@EXAMPLE.TEST", "hash");
        var accounts = new UserAccounts(new UserStore(user), new TestPasswords(PasswordVerification.Valid));

        Assert.That(await accounts.GetUserNameAsync(user.Id, CancellationToken.None), Is.EqualTo("Ana Silva"));
        Assert.That(await accounts.GetUserNameAsync(Guid.NewGuid(), CancellationToken.None), Is.Null);
    }

    private sealed class UserStore(InventoryUser? user) : IUserStore
    {
        public (Guid, string, string, CancellationToken)? Replacement { get; private set; }

        public Task<InventoryUser?> FindByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(id == user?.Id ? user : null);

        public Task InsertIfNewAsync(InventoryUser user, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InventoryUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
            Task.FromResult(normalizedEmail == user?.NormalizedEmail ? user : null);

        public Task TryReplaceHashAsync(Guid id, string currentHash, string replacementHash, CancellationToken cancellationToken)
        {
            Replacement = (id, currentHash, replacementHash, cancellationToken);
            return Task.CompletedTask;
        }
    }

    private sealed class TestPasswords(PasswordVerification result) : IUserPasswords
    {
        public bool DummyVerificationCalled { get; private set; }
        public string Hash(string password) => "new-hash";

        public PasswordVerification Verify(string? passwordHash, string password)
        {
            DummyVerificationCalled = passwordHash is null;
            return result;
        }
    }
}
