namespace InterviewScheduler.Domain;

/// <summary>
/// A side effect (an email or SMS) recorded in the same transaction as the change that caused it,
/// and delivered later by <see cref="Outbox.OutboxProcessor"/>. This way a booking is never saved
/// without its notifications, and a notify outage never fails a booking.
/// </summary>
public sealed class OutboxMessage : ITenantOwned
{
    private OutboxMessage(Guid id, Guid orgId, string type, string payloadJson, DateTime createdAtUtc)
    {
        Id = id;
        OrgId = orgId;
        Type = type;
        PayloadJson = payloadJson;
        CreatedAtUtc = createdAtUtc;
        NextAttemptAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; }

    public Guid OrgId { get; private set; }

    public string Type { get; private set; }

    public string PayloadJson { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Set once the message has been delivered. Null means still pending.</summary>
    public DateTime? ProcessedAtUtc { get; private set; }

    // Delivery bookkeeping, beyond the minimal model: needed for retries and for running more than one instance.

    public int AttemptCount { get; private set; }

    /// <summary>Earliest time the message may be picked up: the retry backoff, or the lease of the instance holding it.</summary>
    public DateTime NextAttemptAtUtc { get; private set; }

    /// <summary>Identifies the dispatch batch currently holding the message, so two instances never send it together.</summary>
    public Guid? LockToken { get; private set; }

    public string? LastError { get; private set; }

    public static OutboxMessage Create(Guid orgId, string type, string payloadJson, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);
        if (nowUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Value must be a UTC DateTime.", nameof(nowUtc));
        }

        return new OutboxMessage(Guid.NewGuid(), orgId, type, payloadJson, nowUtc);
    }
}
