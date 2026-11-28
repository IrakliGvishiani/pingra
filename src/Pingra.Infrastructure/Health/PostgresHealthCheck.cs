using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Pingra.Infrastructure.Persistence;

namespace Pingra.Infrastructure.Health;

internal sealed class PostgresHealthCheck(PingraDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken);
            return HealthCheckResult.Healthy("PostgreSQL reachable");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The description is returned to clients, so it never contains exception details.
            return new HealthCheckResult(context.Registration.FailureStatus, "PostgreSQL unreachable", ex);
        }
    }
}
