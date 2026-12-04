using InterviewScheduler.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InterviewScheduler.Health;

/// <summary>
/// Not ready while the database has migrations this build expects but that have not been applied. Migrations run as
/// a separate step, so an instance started before that step finished (or after it failed) stays out of rotation
/// instead of failing requests against a schema it does not match.
/// </summary>
internal sealed class DatabaseSchemaHealthCheck(SchedulerDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!db.Database.IsSqlServer())
        {
            return HealthCheckResult.Healthy("Development database created from the model; no migrations.");
        }

        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        return pending.Count == 0
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"{pending.Count} migration(s) not applied, the latest {pending[^1]}. Run the migration bundle.");
    }
}
