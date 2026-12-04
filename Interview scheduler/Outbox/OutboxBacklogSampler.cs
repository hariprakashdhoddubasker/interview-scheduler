using InterviewScheduler.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Outbox;

/// <summary>Reads the outbox backlog for the gauges in <see cref="OutboxMetrics"/>. Covers every organisation.</summary>
public sealed class OutboxBacklogSampler(SchedulerDbContext db, OutboxMetrics metrics, IOptions<OutboxOptions> options)
{
    public async Task SampleAsync(CancellationToken cancellationToken)
    {
        var maxAttempts = options.Value.MaxAttempts;
        var undelivered = db.OutboxMessages.IgnoreQueryFilters().AsNoTracking().Where(m => m.ProcessedAtUtc == null);
        var pending = undelivered.Where(m => m.AttemptCount < maxAttempts);

        var pendingCount = await pending.LongCountAsync(cancellationToken);
        var oldestPending = await pending
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => (DateTime?)m.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
        var deadLetteredCount = await undelivered.LongCountAsync(m => m.AttemptCount >= maxAttempts, cancellationToken);

        metrics.UpdateBacklog(pendingCount, oldestPending, deadLetteredCount);
    }
}
