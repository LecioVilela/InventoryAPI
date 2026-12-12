using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Inventory.IntegrationTests;

internal sealed class InventoryApiFactory(string environment = "Development") : WebApplicationFactory<Program>
{
    internal static readonly byte[] SigningKey = RandomNumberGenerator.GetBytes(64);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Inventory:ApplyLocalMigrations"] = "false",
                ["Jwt:Issuer"] = "InventoryAPI.Tests",
                ["Jwt:Audience"] = "InventoryMobile.Tests",
                ["Jwt:SigningKey"] = Convert.ToBase64String(SigningKey)
            }));
    }
}
