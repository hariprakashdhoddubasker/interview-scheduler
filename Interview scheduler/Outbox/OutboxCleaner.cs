using InterviewScheduler.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Outbox;

/// <summary>
/// Deletes delivered outbox messages older than <see cref="OutboxOptions.RetentionPeriod"/>, across every
/// organisation. Dead-lettered messages are kept. Safe with several instances running: deleting a row twice is harmless.
/// </summary>
public sealed partial class OutboxCleaner(
    SchedulerDbContext db,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxCleaner> logger)
{
    /// <returns>The number of messages deleted.</returns>
    public async Task<int> DeleteDeliveredAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var cutoff = clock.GetUtcNow().UtcDateTime - settings.RetentionPeriod;
        var expired = db.OutboxMessages.IgnoreQueryFilters()
            .Where(m => m.ProcessedAtUtc != null && m.ProcessedAtUtc < cutoff);

        var deleted = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            // Select then delete by id: short statements, and it works the same on every provider.
            var ids = await expired
                .OrderBy(m => m.ProcessedAtUtc)
                .Select(m => m.Id)
                .Take(settings.CleanupBatchSize)
                .ToListAsync(cancellationToken);

            if (ids.Count == 0)
            {
                break;
            }

            deleted += await expired.Where(m => ids.Contains(m.Id)).ExecuteDeleteAsync(cancellationToken);

            if (ids.Count < settings.CleanupBatchSize)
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

    [LoggerMessage(EventId = 1101, Level = LogLevel.Information,
        Message = "Deleted {Count} delivered outbox messages processed before {CutoffUtc:O}")]
    private static partial void LogDeleted(ILogger logger, int count, DateTime cutoffUtc);
}
