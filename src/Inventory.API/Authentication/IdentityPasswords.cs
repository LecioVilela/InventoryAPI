using System.Security.Cryptography;
using Inventory.Application.Users;
using Microsoft.AspNetCore.Identity;

namespace Inventory.API.Authentication;

internal sealed class IdentityPasswords(IPasswordHasher<object> hasher) : IUserPasswords
{
    private static readonly object PasswordOwner = new();
    private readonly string dummyHash = hasher.HashPassword(PasswordOwner, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    public string Hash(string password) => hasher.HashPassword(PasswordOwner, password);

    public PasswordVerification Verify(string? passwordHash, string password)
    {
        var result = hasher.VerifyHashedPassword(PasswordOwner, passwordHash ?? dummyHash, password);
        return result switch
        {
            PasswordVerificationResult.Success => PasswordVerification.Valid,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordVerification.RehashNeeded,
            _ => PasswordVerification.Invalid
        };
    }
}
