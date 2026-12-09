using System.Net;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture]
public sealed class PostgresIntegrationTests
{
    [Test]
    public async Task Missing_database_configuration_leaves_liveness_healthy_and_readiness_unhealthy()
    {
        using var factory = new InventoryApiFactory();
        using var app = WithRuntimeConnection(factory, null);
        using var client = app.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        using var liveness = await client.GetAsync("/health");
        using var readiness = await client.GetAsync("/health/ready");
        Assert.Multiple(() =>
        {
            Assert.That(liveness.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(readiness.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(readiness.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        });
    }

    [Test]
    public async Task Unreachable_postgres_returns_problem_details_without_connection_information()
    {
        var socketPath = $"/inventory-missing-{Guid.NewGuid():N}";
        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = socketPath,
            Database = "inventory_test",
            Username = "inventory_test_app"
        };
        using var factory = new InventoryApiFactory();
        using var app = WithRuntimeConnection(factory, connection.ConnectionString);
        using var client = app.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        using var response = await client.GetAsync("/health/ready");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain(socketPath));
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Runtime_connects_with_a_scoped_context_and_cannot_create_objects_or_use_the_dev_database()
    {
        var connection = GetTestConnection("InventoryTest", "inventory_test_app");
        using var factory = new InventoryApiFactory();
        using var app = WithRuntimeConnection(factory, connection);
        using var client = app.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var response = await client.GetAsync("/health/ready");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        await using var scope = app.Services.CreateAsyncScope();
        await using var otherScope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        Assert.Multiple(() =>
        {
            Assert.That(database, Is.SameAs(scope.ServiceProvider.GetRequiredService<InventoryDbContext>()));
            Assert.That(database, Is.Not.SameAs(otherScope.ServiceProvider.GetRequiredService<InventoryDbContext>()));
            Assert.That(database.Database.ProviderName, Is.EqualTo("Npgsql.EntityFrameworkCore.PostgreSQL"));
        });
        Assert.That(await database.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(), Is.EqualTo(1));

        var restricted = await database.Database.SqlQueryRaw<bool>("""
            SELECT current_database() = 'inventory_test'
                AND current_user = 'inventory_test_app'
                AND NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)
                AND has_schema_privilege(current_user, 'inventory', 'USAGE')
                AND NOT has_schema_privilege(current_user, 'inventory', 'CREATE')
                AND NOT has_schema_privilege(current_user, 'inventory_migrations', 'USAGE')
                AND NOT has_schema_privilege(current_user, 'public', 'CREATE')
                AND NOT has_database_privilege(current_user, current_database(), 'CREATE')
                AND NOT has_database_privilege(current_user, current_database(), 'TEMP')
                AND NOT has_database_privilege(current_user, 'inventory_dev', 'CONNECT') AS "Value"
            FROM pg_roles WHERE rolname = current_user
            """).SingleAsync();
        Assert.That(restricted, Is.True, "The test runtime role should have only its intended database and schema privileges.");
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Migrator_can_manage_only_the_inventory_schemas_in_the_test_database()
    {
        var connection = GetTestConnection("InventoryTestMigrations", "inventory_test_migrator");
        await using var database = InventoryPersistence.CreateMigrationContext(connection);
        var canMigrate = await database.Database.SqlQueryRaw<bool>("""
            SELECT current_database() = 'inventory_test'
                AND current_user = 'inventory_test_migrator'
                AND NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls)
                AND has_schema_privilege(current_user, 'inventory', 'CREATE')
                AND has_schema_privilege(current_user, 'inventory_migrations', 'CREATE')
                AND NOT has_schema_privilege(current_user, 'public', 'CREATE')
                AND NOT has_database_privilege(current_user, current_database(), 'CREATE')
                AND NOT has_database_privilege(current_user, 'inventory_dev', 'CONNECT') AS "Value"
            FROM pg_roles WHERE rolname = current_user
            """).SingleAsync();
        Assert.That(canMigrate, Is.True, "The test migrator should own the assigned schemas in the test database.");
    }

    internal static WebApplicationFactory<Program> WithRuntimeConnection(
        WebApplicationFactory<Program> factory, string? connection) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Inventory"] = connection
            })));

    internal static string GetTestConnection(string name, string username)
    {
        if (Environment.GetEnvironmentVariable("INVENTORY_POSTGRES_TESTS") != "1")
        {
            Assert.Ignore("Set INVENTORY_POSTGRES_TESTS=1 to run the isolated PostgreSQL cases.");
        }

        var configuration = new ConfigurationBuilder().AddUserSecrets<Program>(optional: true)
            .AddEnvironmentVariables().Build();
        var connection = configuration.GetConnectionString(name);
        if (string.IsNullOrWhiteSpace(connection))
        {
            throw new InvalidOperationException($"Configure the test connection '{name}' before running PostgreSQL tests.");
        }

        NpgsqlConnectionStringBuilder settings;
        try
        {
            settings = new NpgsqlConnectionStringBuilder(connection);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException($"The test connection '{name}' is invalid.");
        }

        if (settings.Host is not ("127.0.0.1" or "::1" or "localhost")
            || settings.Database != "inventory_test" || settings.Username != username)
        {
            throw new InvalidOperationException($"The test connection '{name}' must use its dedicated local test database and role.");
        }

        return connection;
    }
}
