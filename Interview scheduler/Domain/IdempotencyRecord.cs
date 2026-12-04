namespace InterviewScheduler.Domain;

/// <summary>
/// The response to a successful booking made with an Idempotency-Key. It is saved in the same transaction as the
/// booking, so a record exists exactly when the booking does. A retry with the same key in the same organisation
/// gets this response back instead of a second booking.
/// </summary>
public sealed class IdempotencyRecord(
    Guid orgId,
    string key,
    string requestHash,
    Guid interviewId,
    string responseJson,
    Guid createdByUserId,
    DateTime createdAtUtc) : ITenantOwned
{
    public const int MaxKeyLength = 255;

    public Guid OrgId { get; private set; } = orgId;

    /// <summary>The client's Idempotency-Key header value. Case-sensitive.</summary>
    public string Key { get; private set; } = key;

    /// <summary>SHA-256 of the normalised request, to refuse the same key reused for a different request.</summary>
    public string RequestHash { get; private set; } = requestHash;

    public Guid InterviewId { get; private set; } = interviewId;

    public string ResponseJson { get; private set; } = responseJson;

    public Guid CreatedByUserId { get; private set; } = createdByUserId;

    public DateTime CreatedAtUtc { get; private set; } = createdAtUtc;
}
