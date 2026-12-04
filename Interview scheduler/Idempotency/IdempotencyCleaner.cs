using InterviewScheduler.BackgroundJobs;
using InterviewScheduler.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Idempotency;

/// <summary>Deletes idempotency records older than <see cref="IdempotencyOptions.RetentionPeriod"/>, in every organisation.</summary>
public sealed partial class IdempotencyCleaner(
    SchedulerDbContext db,
    TimeProvider clock,
    IOptions<IdempotencyOptions> options,
    ILogger<IdempotencyCleaner> logger)
{
    /// <returns>The number of records deleted.</returns>
    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var cutoff = clock.GetUtcNow().UtcDateTime - settings.RetentionPeriod;
        var expired = db.IdempotencyRecords.IgnoreQueryFilters().Where(r => r.CreatedAtUtc < cutoff);

        var deleted = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var keys = await expired
                .OrderBy(r => r.CreatedAtUtc)
                .Select(r => new { r.OrgId, r.Key })
                .Take(settings.CleanupBatchSize)
                .ToListAsync(cancellationToken);

            if (keys.Count == 0)
            {
                break;
            }

            foreach (var org in keys.GroupBy(k => k.OrgId))
            {
                var orgId = org.Key;
                var orgKeys = org.Select(k => k.Key).ToList();
                deleted += await expired.Where(r => r.OrgId == orgId && orgKeys.Contains(r.Key)).ExecuteDeleteAsync(cancellationToken);
            }

            if (keys.Count < settings.CleanupBatchSize)
            {
                break;
            }
        }

        if (deleted > 0)
        {
            LogDeleted(logger, deleted, cutoff);
        }

        return deleted;
    }

    [LoggerMessage(EventId = 2101, Level = LogLevel.Information,
        Message = "Deleted {Count} idempotency records created before {CutoffUtc:O}")]
    private static partial void LogDeleted(ILogger logger, int count, DateTime cutoffUtc);
}

internal sealed class IdempotencyCleanupService(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    IOptions<IdempotencyOptions> options,
    ILogger<IdempotencyCleanupService> logger) : PeriodicBackgroundService(scopeFactory, clock, logger)
{
    protected override TimeSpan Interval => options.Value.CleanupInterval;

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<IdempotencyCleaner>().DeleteExpiredAsync(cancellationToken);
}
