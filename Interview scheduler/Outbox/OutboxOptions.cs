using System.ComponentModel.DataAnnotations;

namespace InterviewScheduler.Outbox;

public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>Turn off to run an instance that serves the API but sends nothing.</summary>
    public bool Enabled { get; init; } = true;

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    [Range(1, 500)]
    public int BatchSize { get; init; } = 20;

    /// <summary>After this many failed sends a message is left as dead-lettered for someone to look at.</summary>
    [Range(1, 100)]
    public int MaxAttempts { get; init; } = 10;

    /// <summary>How long a claimed message is held. Must be longer than one send, including HTTP retries.</summary>
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromMinutes(2);

    public TimeSpan InitialRetryDelay { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromMinutes(15);
}
