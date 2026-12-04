namespace InterviewScheduler.Domain;

public sealed class Interview : ITenantOwned
{
    public Interview(
        Guid id,
        Guid orgId,
        Guid candidateId,
        Guid interviewerId,
        DateTime scheduledAtUtc,
        Guid createdByUserId,
        DateTime createdAtUtc)
    {
        EnsureUtc(scheduledAtUtc, nameof(scheduledAtUtc));
        EnsureUtc(createdAtUtc, nameof(createdAtUtc));

        Id = id;
        OrgId = orgId;
        CandidateId = candidateId;
        InterviewerId = interviewerId;
        ScheduledAtUtc = scheduledAtUtc;
        CreatedByUserId = createdByUserId;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; }

    public Guid OrgId { get; private set; }

    public Guid CandidateId { get; private set; }

    /// <summary>The <see cref="User"/> conducting the interview.</summary>
    public Guid InterviewerId { get; private set; }

    public DateTime ScheduledAtUtc { get; private set; }

    public Guid CreatedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    private static void EnsureUtc(DateTime value, string paramName)
    {
        if (value.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Value must be a UTC DateTime.", paramName);
        }
    }
}
