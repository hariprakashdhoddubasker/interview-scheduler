namespace InterviewScheduler.Domain;

public sealed class Interview : ITenantOwned
{
    public const int DefaultDurationMinutes = 60;
    public const int MinDurationMinutes = 5;
    public const int MaxDurationMinutes = 480;

    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(MaxDurationMinutes);

    public Interview(
        Guid id,
        Guid orgId,
        Guid candidateId,
        Guid interviewerId,
        DateTime scheduledAtUtc,
        int durationMinutes,
        string candidateEmail,
        string candidatePhone,
        Guid createdByUserId,
        DateTime createdAtUtc,
        string? correlationId)
    {
        EnsureUtc(scheduledAtUtc, nameof(scheduledAtUtc));
        EnsureUtc(createdAtUtc, nameof(createdAtUtc));
        ArgumentOutOfRangeException.ThrowIfLessThan(durationMinutes, MinDurationMinutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(durationMinutes, MaxDurationMinutes);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateEmail);
        ArgumentException.ThrowIfNullOrWhiteSpace(candidatePhone);

        Id = id;
        OrgId = orgId;
        CandidateId = candidateId;
        InterviewerId = interviewerId;
        ScheduledAtUtc = scheduledAtUtc;
        DurationMinutes = durationMinutes;
        EndsAtUtc = scheduledAtUtc.AddMinutes(durationMinutes);
        CandidateEmail = candidateEmail;
        CandidatePhone = candidatePhone;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc;
        CorrelationId = correlationId;
    }

    public Guid Id { get; private set; }

    public Guid OrgId { get; private set; }

    public Guid CandidateId { get; private set; }

    /// <summary>The <see cref="User"/> conducting the interview.</summary>
    public Guid InterviewerId { get; private set; }

    public DateTime ScheduledAtUtc { get; private set; }

    public int DurationMinutes { get; private set; }

    /// <summary>Stored, not computed, so the overlap query can compare it in SQL.</summary>
    public DateTime EndsAtUtc { get; private set; }

    /// <summary>The candidate's email as given for this booking; the candidate's own record may change later.</summary>
    public string CandidateEmail { get; private set; }

    /// <summary>The candidate's phone as given for this booking; the candidate's own record may change later.</summary>
    public string CandidatePhone { get; private set; }

    public Guid CreatedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>
    /// The correlation id of the booking request. The same id is on the interview's outbox messages, in the logs and
    /// traces, and on the calls to the notify service. Null only for interviews booked before it was recorded.
    /// </summary>
    public string? CorrelationId { get; private set; }

    private static void EnsureUtc(DateTime value, string paramName)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Value must be a UTC DateTime.", paramName);
        }
    }
}
