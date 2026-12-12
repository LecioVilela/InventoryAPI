using Inventory.Infrastructure.Persistence.Catalog;
using Inventory.Application.Categories;
using Inventory.Infrastructure.Persistence.Categories;
using Inventory.Application.Users;
using Inventory.Infrastructure.Persistence.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Inventory.Infrastructure.Persistence;

public static class InventoryPersistence
{
    public static IServiceCollection AddInventoryPersistence(this IServiceCollection services)
    {
        services.AddScoped<CatalogStore>();
        services.AddScoped<StockStore>();
        services.AddScoped<IUserStore, PostgresUserStore>();
        services.AddScoped<ICategoryStore, PostgresCategoryStore>();
        services.AddOptions<InventoryDatabaseOptions>()
            .Configure<IConfiguration>((options, configuration) =>
                options.ConnectionString = Normalize(configuration.GetConnectionString("Inventory"), migration: false,
                    requiredDatabase: configuration["Inventory:RequiredRuntimeDatabase"]))
            .ValidateOnStart();

        return services.AddDbContext<InventoryDbContext>((provider, options) =>
            Configure(options, provider.GetRequiredService<IOptions<InventoryDatabaseOptions>>().Value.ConnectionString));
    }

    public static InventoryDbContext CreateMigrationContext(string? connectionString, string? requiredDatabase = null)
    {
        var options = new DbContextOptionsBuilder<InventoryDbContext>();
        Configure(options, Normalize(connectionString, migration: true, requiredDatabase));
        return new InventoryDbContext(options.Options);
    }

    internal static void ValidateLocalConnections(string database, string? runtime, string? migrator)
    {
        var app = Normalize(runtime, migration: false);
        var admin = Normalize(migrator, migration: true, requiredDatabase: database);
        if (app is null || admin is null)
        {
            throw new InvalidOperationException($"Configure both runtime and migration connections for {database}. See docs/postgresql.md.");
        }

        var target = new NpgsqlConnectionStringBuilder(app);
        var migrationTarget = new NpgsqlConnectionStringBuilder(admin);
        var local = database == "inventory_dev"
            ? target.Host == "127.0.0.1" && target.Port == 5432
            : target.Host is "127.0.0.1" or "::1" or "localhost";
        if (!local || target.Database != database || target.Host != migrationTarget.Host || target.Port != migrationTarget.Port)
        {
            throw new InvalidOperationException($"Both connections must target the same local {database} instance.");
        }
    }

    private static void Configure(DbContextOptionsBuilder options, string? connectionString)
    {
        options.UseNpgsql(connectionString, postgres =>
            postgres.MigrationsHistoryTable("__EFMigrationsHistory", "inventory_migrations"));
        options.EnableSensitiveDataLogging(false);
    }

    private static string? Normalize(string? connectionString, bool migration, string? requiredDatabase = null)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        NpgsqlConnectionStringBuilder settings;
        try
        {
            settings = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("The PostgreSQL connection configuration is invalid.");
        }

        if (string.IsNullOrWhiteSpace(settings.Host) || string.IsNullOrWhiteSpace(settings.Database)
            || string.IsNullOrWhiteSpace(settings.Username))
        {
            throw new InvalidOperationException("PostgreSQL requires an explicit Host, Database and Username.");
        }

        var isDedicatedRole = migration
            ? (settings.Database, settings.Username) is ("inventory_dev", "inventory_migrator")
                or ("inventory_test", "inventory_test_migrator")
            : (settings.Database, settings.Username) is ("inventory_dev", "inventory_app")
                or ("inventory_test", "inventory_test_app");
        if (!isDedicatedRole || (requiredDatabase is not null && settings.Database != requiredDatabase))
        {
            throw new InvalidOperationException("Use a dedicated InventoryAPI database and role for this operation.");
        }

        if (!migration && requiredDatabase is not null && (settings.Host != "127.0.0.1" || settings.Port != 5432))
        {
            throw new InvalidOperationException("The local development database must use 127.0.0.1:5432.");
        }

        settings.Timeout = 5;
        settings.CommandTimeout = 15;
        settings.PersistSecurityInfo = false;
        settings.IncludeErrorDetail = false;
        settings.LogParameters = false;
        return settings.ConnectionString;
    }

    private sealed class InventoryDatabaseOptions
    {
        public string? ConnectionString { get; set; }
    }
}
