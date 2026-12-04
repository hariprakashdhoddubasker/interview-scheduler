using System.ComponentModel.DataAnnotations;

namespace InterviewScheduler.Idempotency;

public sealed class IdempotencyOptions
{
    public const string SectionName = "Idempotency";

    /// <summary>
    /// How long a key is remembered. A retry after this creates a booking again, but the overlap check still stops
    /// it, because it overlaps the booking it repeats.
    /// </summary>
    [Range(typeof(TimeSpan), "01:00:00", "30.00:00:00")]
    public TimeSpan RetentionPeriod { get; init; } = TimeSpan.FromHours(24);

    public bool CleanupEnabled { get; init; } = true;

    [Range(typeof(TimeSpan), "00:01:00", "1.00:00:00")]
    public TimeSpan CleanupInterval { get; init; } = TimeSpan.FromHours(1);

    [Range(1, 10_000)]
    public int CleanupBatchSize { get; init; } = 1000;
}
