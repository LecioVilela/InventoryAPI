using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Inventory.API.Hosting;

internal sealed class PostgresReadinessCheck(InventoryDbContext database) : IHealthCheck
{
    public const string ReadinessTag = "readiness";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(database.Database.GetConnectionString()))
        {
            return HealthCheckResult.Unhealthy();
        }

        var connected = await database.Database.CanConnectAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return connected ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }
}
