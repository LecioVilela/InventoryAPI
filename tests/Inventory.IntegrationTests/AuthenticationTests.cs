using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Inventory.Application.Users;
using Inventory.Domain.Users;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture]
public sealed class AuthenticationTests
{
    private const string TestPassword = "synthetic-long-password";
    private const string OtherPassword = "different-synthetic-password";

    [Test]
    public async Task Invalid_registration_and_login_return_validation_problem_details()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);

        using var registration = await client.PostAsJsonAsync("/api/users",
            new { Username = "demo", Email = "invalid-email", Password = TestPassword });
        using var login = await client.PutAsJsonAsync("/api/users/login",
            new { Email = "demo@example.test", Password = "" });
        Assert.Multiple(() =>
        {
            Assert.That(registration.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(registration.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
            Assert.That(login.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        });
    }

    [Test]
    public async Task Registration_rejects_a_username_containing_a_null_character_before_persistence()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);

        using var response = await client.PostAsJsonAsync("/api/users",
            new { Username = "demo\0name", Email = "demo@example.test", Password = TestPassword });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(problem.RootElement.GetProperty("errors").TryGetProperty("username", out _), Is.True);
    }

    [Test]
    public async Task Registration_rejects_a_username_outside_the_letters_only_rule()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);

        foreach (var username in new[] { "John3", "Jo.hn", "José", "Ana  Silva", " Ana", "Ana " })
        {
            using var response = await client.PostAsJsonAsync("/api/users",
                new { Username = username, Email = "demo@example.test", Password = TestPassword });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), username);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.That(problem.RootElement.GetProperty("errors").TryGetProperty("username", out _), Is.True, username);
        }
    }

    [Test]
    public async Task Database_failure_returns_problem_details_without_exposing_credentials_or_exception()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);
        const string email = "demo@example.test";

        using var response = await client.PostAsJsonAsync("/api/users",
            new { Username = "demo", Email = email, Password = TestPassword });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.InternalServerError));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        var body = await response.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Not.Contain(TestPassword).And.Not.Contain(email));
            Assert.That(body, Does.Not.Contain("Npgsql").And.Not.Contain("ConnectionString"));
        });
    }

    [Test]
    public void Identity_hasher_salts_passwords_and_verifies_only_the_original_password()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        var service = app.Services.GetRequiredService<IUserPasswords>();
        var first = service.Hash(TestPassword);
        var second = service.Hash(TestPassword);

        Assert.Multiple(() =>
        {
            Assert.That(first == TestPassword, Is.False);
            Assert.That(first == second, Is.False);
            Assert.That(service.Verify(first, TestPassword), Is.EqualTo(PasswordVerification.Valid));
            Assert.That(service.Verify(first, OtherPassword), Is.EqualTo(PasswordVerification.Invalid));
        });
    }

    [TestCase("missing")]
    [TestCase("malformed")]
    [TestCase("wrong-signature")]
    [TestCase("wrong-issuer")]
    [TestCase("wrong-audience")]
    [TestCase("audience-with-trailing-slash")]
    [TestCase("expired")]
    [TestCase("unsupported-algorithm")]
    [TestCase("invalid-subject")]
    public async Task Protected_identity_route_rejects_invalid_or_missing_bearer_tokens(string scenario)
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);
        if (scenario != "missing")
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer",
                scenario == "malformed" ? "malformed.token" : CreateToken(scenario));
        }

        using var response = await client.GetAsync("/api/users/me");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.WwwAuthenticate.Select(header => header.Scheme), Does.Contain("Bearer"));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
    }

    [Test]
    public async Task Protected_identity_route_accepts_a_correctly_signed_token()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        var id = Guid.NewGuid();
        using var withUser = app.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddScoped<IUserStore>(_ => new FixedUserStore(new InventoryUser(id, "Ana Silva", "A@B.C", "hash")))));
        using var client = CreateClient(withUser);
        client.DefaultRequestHeaders.Authorization = new("Bearer", CreateToken("valid", id));
        using var response = await client.GetAsync("/api/users/me");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("userId").GetGuid(), Is.EqualTo(id));
        Assert.That(json.RootElement.GetProperty("userName").GetString(), Is.EqualTo("Ana Silva"));
    }

    [Test]
    public async Task Identity_route_returns_401_when_the_token_user_no_longer_exists()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var withoutUser = app.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddScoped<IUserStore>(_ => new FixedUserStore(null))));
        using var client = CreateClient(withoutUser);
        client.DefaultRequestHeaders.Authorization = new("Bearer", CreateToken("valid", Guid.NewGuid()));
        using var response = await client.GetAsync("/api/users/me");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.WwwAuthenticate.Select(header => header.Scheme), Does.Contain("Bearer"));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
    }

    private sealed class FixedUserStore(InventoryUser? user) : IUserStore
    {
        public Task InsertIfNewAsync(InventoryUser user, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<InventoryUser?> FindByIdAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(id == user?.Id ? user : null);

        public Task<InventoryUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task TryReplaceHashAsync(Guid id, string currentHash, string replacementHash,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }


    [Test]
    public async Task Native_openapi_describes_anonymous_credentials_and_bearer_protected_identity()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = json.RootElement.GetProperty("paths");
        var registration = paths.GetProperty("/api/users").GetProperty("post");
        var login = paths.GetProperty("/api/users/login").GetProperty("put");
        var me = paths.GetProperty("/api/users/me").GetProperty("get");

        Assert.Multiple(() =>
        {
            Assert.That(!registration.TryGetProperty("security", out var registrationSecurity)
                || registrationSecurity.GetArrayLength() == 0, Is.True);
            Assert.That(!login.TryGetProperty("security", out var loginSecurity)
                || loginSecurity.GetArrayLength() == 0, Is.True);
            Assert.That(registration.TryGetProperty("requestBody", out _), Is.True);
            Assert.That(login.TryGetProperty("requestBody", out _), Is.True);
            Assert.That(login.GetProperty("responses").TryGetProperty("401", out _), Is.True);
            Assert.That(me.GetProperty("security")[0].TryGetProperty("Bearer", out _), Is.True);
        });
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Registration_and_login_preserve_mobile_contract_and_reject_invalid_credentials()
    {
        var connection = PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app");
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, connection);
        using var client = CreateClient(app);
        var email = $"inventory-{Guid.NewGuid():N}@example.test";
        var clientAssignedId = Guid.NewGuid();

        using var registration = await client.PostAsJsonAsync("/api/users",
            new { UserId = clientAssignedId, Username = "demo", Email = email, Password = TestPassword });
        using var duplicate = await client.PostAsJsonAsync("/api/users",
            new { Username = "replacement", Email = email.ToUpperInvariant(), Password = OtherPassword });
        Assert.That(registration.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(await registration.Content.ReadAsStringAsync(), Is.Empty);

        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var user = await database.Set<InventoryUser>().SingleAsync(row => row.NormalizedEmail == email.ToUpperInvariant());
        Assert.That(user.Id, Is.Not.EqualTo(clientAssignedId));
        Assert.That(user.Username, Is.EqualTo("demo"));
        Assert.That(user.PasswordHash == TestPassword, Is.False);
        var hasOnlyNeededGrants = await database.Database.SqlQueryRaw<bool>("""
            SELECT has_table_privilege(current_user, 'inventory.users', 'SELECT')
                AND has_table_privilege(current_user, 'inventory.users', 'INSERT')
                AND has_column_privilege(current_user, 'inventory.users', 'password_hash', 'UPDATE')
                AND NOT has_column_privilege(current_user, 'inventory.users', 'normalized_email', 'UPDATE')
                AND NOT has_table_privilege(current_user, 'inventory.users', 'DELETE')
                AND NOT has_schema_privilege(current_user, 'inventory_migrations', 'USAGE') AS "Value"
            """).SingleAsync();
        Assert.That(hasOnlyNeededGrants, Is.True, "The runtime can only access user data needed for registration and login.");

        using var login = await client.PutAsJsonAsync("/api/users/login", new { Email = email, Password = TestPassword });
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(login.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.EnumerateObject().Select(field => field.Name), Is.EqualTo(new[] { "AccessToken" }));
        var token = json.RootElement.GetProperty("AccessToken").GetString();

        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/users/me");
        me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var identity = await client.SendAsync(me);
        Assert.That(identity.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var identityBody = JsonDocument.Parse(await identity.Content.ReadAsStringAsync());
        Assert.That(identityBody.RootElement.GetProperty("userId").GetGuid(), Is.EqualTo(user.Id));

        using var wrong = await client.PutAsJsonAsync("/api/users/login", new { Email = email, Password = OtherPassword });
        using var unknown = await client.PutAsJsonAsync("/api/users/login",
            new { Email = $"unknown-{Guid.NewGuid():N}@example.test", Password = OtherPassword });
        foreach (var failed in new[] { wrong, unknown })
        {
            Assert.That(failed.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            using var problem = JsonDocument.Parse(await failed.Content.ReadAsStringAsync());
            Assert.That(problem.RootElement.GetProperty("title").GetString(), Is.EqualTo("Invalid credentials."));
            Assert.That(problem.RootElement.TryGetProperty("AccessToken", out _), Is.False);
        }
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Concurrent_registration_of_the_same_normalized_email_persists_once()
    {
        var connection = PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app");
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, connection);
        using var client = CreateClient(app);
        var email = $"inventory-{Guid.NewGuid():N}@example.test";

        var requests = await Task.WhenAll(
            client.PostAsJsonAsync("/api/users", new { Username = "first", Email = email, Password = TestPassword }),
            client.PostAsJsonAsync("/api/users", new { Username = "second", Email = email.ToUpperInvariant(), Password = TestPassword }));
        using var first = requests[0];
        using var second = requests[1];
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var count = await database.Set<InventoryUser>().CountAsync(row => row.NormalizedEmail == email.ToUpperInvariant());
        Assert.That(count, Is.EqualTo(1));
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> app) =>
        app.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    private static string CreateToken(string scenario, Guid? userId = null)
    {
        var now = DateTime.UtcNow;
        var key = scenario == "wrong-signature" ? RandomNumberGenerator.GetBytes(32) : InventoryApiFactory.SigningKey;
        var algorithm = scenario == "unsupported-algorithm" ? SecurityAlgorithms.HmacSha512 : SecurityAlgorithms.HmacSha256;
        var subject = scenario == "invalid-subject" ? "invalid" : (userId ?? Guid.NewGuid()).ToString("D");
        var audience = scenario switch
        {
            "wrong-audience" => "other-audience",
            "audience-with-trailing-slash" => "InventoryMobile.Tests/",
            _ => "InventoryMobile.Tests"
        };
        var token = new JwtSecurityToken(
            scenario == "wrong-issuer" ? "other-issuer" : "InventoryAPI.Tests",
            audience,
            [new Claim(JwtRegisteredClaimNames.Sub, subject)],
            notBefore: now.AddMinutes(-5),
            expires: scenario == "expired" ? now.AddMinutes(-2) : now.AddMinutes(2),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(key), algorithm));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
