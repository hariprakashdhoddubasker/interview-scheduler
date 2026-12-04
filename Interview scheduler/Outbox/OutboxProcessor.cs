using Microsoft.Extensions.Options;

namespace InterviewScheduler.Outbox;

/// <summary>Polls the outbox and hands each batch to a fresh <see cref="OutboxDispatcher"/>.</summary>
internal sealed class OutboxProcessor(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<OutboxProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        using var timer = new PeriodicTimer(settings.PollInterval, clock);

        do
        {
            try
            {
                int claimed;
                do
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcher>();
                    claimed = await dispatcher.DispatchPendingAsync(stoppingToken);
                }
                while (claimed == settings.BatchSize && !stoppingToken.IsCancellationRequested); // drain a backlog
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // For example the database is unreachable. Keep polling; the next tick tries again.
                logger.LogError(ex, "Outbox poll failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
