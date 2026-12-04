using InterviewScheduler.BackgroundJobs;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Outbox;

internal sealed class OutboxCleanupService(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxCleanupService> logger) : PeriodicBackgroundService(scopeFactory, clock, logger)
{
    protected override TimeSpan Interval => options.Value.CleanupInterval;

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<OutboxCleaner>().DeleteDeliveredAsync(cancellationToken);
}

internal sealed class OutboxBacklogSamplerService(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxBacklogSamplerService> logger) : PeriodicBackgroundService(scopeFactory, clock, logger)
{
    protected override TimeSpan Interval => options.Value.MetricsInterval;

    protected override Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<OutboxBacklogSampler>().SampleAsync(cancellationToken);
}
