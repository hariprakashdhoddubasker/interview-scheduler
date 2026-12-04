namespace InterviewScheduler.BackgroundJobs;

/// <summary>
/// Runs a job at start-up and then on a fixed interval, each run in its own DI scope.
/// A failed run is logged and retried at the next tick; it never stops the service.
/// </summary>
internal abstract partial class PeriodicBackgroundService(
    IServiceScopeFactory scopeFactory,
    TimeProvider clock,
    ILogger logger) : BackgroundService
{
    protected abstract TimeSpan Interval { get; }

    protected abstract Task RunOnceAsync(IServiceProvider services, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);

        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await RunOnceAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogRunFailed(logger, GetType().Name, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(EventId = 1201, Level = LogLevel.Error, Message = "{Job} run failed; retrying at the next interval")]
    private static partial void LogRunFailed(ILogger logger, string job, Exception exception);
}
