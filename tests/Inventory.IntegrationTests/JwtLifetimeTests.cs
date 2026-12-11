using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Inventory.API.Authentication;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture]
public sealed class JwtLifetimeTests
{
    [Test]
    public void IssuedAccessTokenIsValidForSixtyMinutes()
    {
        var service = new InventoryJwt("test-issuer", "test-client",
            new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)));
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(service.Issue(Guid.NewGuid()));

        Assert.That(jwt.ValidTo - jwt.ValidFrom, Is.EqualTo(TimeSpan.FromHours(1)));
    }
}
