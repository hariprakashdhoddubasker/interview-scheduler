using System.ComponentModel.DataAnnotations;

namespace InterviewScheduler.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>
    /// Runs the background outbox work on this instance: delivery, cleanup and backlog metrics.
    /// Turn off for an instance that only serves the API.
    /// </summary>
    public bool Enabled { get; init; } = true;

    [Range(typeof(TimeSpan), "00:00:00.100", "01:00:00")]
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    [Range(1, 500)]
    public int BatchSize { get; init; } = 20;

    /// <summary>After this many failed sends a message is left as dead-lettered for someone to look at.</summary>
    [Range(1, 100)]
    public int MaxAttempts { get; init; } = 10;

    /// <summary>
    /// How long one message is held while it is sent. Must be longer than one send including HTTP retries
    /// (the standard resilience handler gives up after 30 seconds). A send that overruns it is logged as a warning.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromMinutes(2);

    public TimeSpan InitialRetryDelay { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Delivered messages older than this are deleted. Dead-lettered messages are never deleted automatically:
    /// someone has to look at them.
    /// </summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "3650.00:00:00")]
    public TimeSpan RetentionPeriod { get; init; } = TimeSpan.FromDays(30);

    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan CleanupInterval { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Rows deleted per statement, so a large backlog never becomes one long, lock-heavy delete.</summary>
    [Range(1, 10_000)]
    public int CleanupBatchSize { get; init; } = 1000;

    /// <summary>How often the backlog gauges (pending, oldest pending age, dead-lettered) are read from the database.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan MetricsInterval { get; init; } = TimeSpan.FromSeconds(30);
}
