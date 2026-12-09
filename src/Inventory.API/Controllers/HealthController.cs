using Inventory.API.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Inventory.API.Controllers;

[ApiController]
[AllowAnonymous]
[Route("health")]
public sealed class HealthController(HealthCheckService healthChecks) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Check API health")]
    [EndpointDescription("Returns the process liveness state, independent of database readiness.")]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
    public Task<ActionResult<HealthResponse>> Get(CancellationToken cancellationToken) =>
        Check(registration => !registration.Tags.Contains(PostgresReadinessCheck.ReadinessTag), cancellationToken);

    [HttpGet("ready")]
    [EndpointSummary("Check database readiness")]
    [EndpointDescription("Checks whether InventoryAPI can connect to PostgreSQL.")]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError, "application/problem+json")]
    public Task<ActionResult<HealthResponse>> Ready(CancellationToken cancellationToken) =>
        Check(registration => registration.Tags.Contains(PostgresReadinessCheck.ReadinessTag), cancellationToken);

    private async Task<ActionResult<HealthResponse>> Check(
        Func<HealthCheckRegistration, bool> predicate, CancellationToken cancellationToken)
    {
        var report = await healthChecks.CheckHealthAsync(predicate, cancellationToken);
        if (report.Status == HealthStatus.Unhealthy)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Ok(new HealthResponse(report.Status.ToString()));
    }
}

public sealed record HealthResponse(string Status);
