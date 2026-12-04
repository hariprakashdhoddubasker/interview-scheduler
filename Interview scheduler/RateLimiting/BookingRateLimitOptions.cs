using System.ComponentModel.DataAnnotations;

namespace InterviewScheduler.RateLimiting;

/// <summary>
/// Token bucket per organisation for booking requests: bursts of up to <see cref="TokenLimit"/>, refilled at
/// <see cref="TokensPerPeriod"/> every <see cref="ReplenishmentPeriod"/>. Defaults allow bursts of 20 and 60 a minute
/// sustained. The limit is per instance: with N instances an organisation can make N times as many requests.
/// </summary>
public sealed class BookingRateLimitOptions
{
    public const string SectionName = "RateLimiting:Booking";

    [Range(1, 100_000)]
    public int TokenLimit { get; init; } = 20;

    [Range(1, 100_000)]
    public int TokensPerPeriod { get; init; } = 10;

    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan ReplenishmentPeriod { get; init; } = TimeSpan.FromSeconds(10);
}
