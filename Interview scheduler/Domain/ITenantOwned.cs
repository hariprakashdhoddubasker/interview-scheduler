namespace InterviewScheduler.Domain;

/// <summary>
/// An entity that belongs to exactly one organisation. Every query over these entities is
/// filtered to the caller's organisation, and every write is checked against it
/// (see <see cref="Persistence.SchedulerDbContext"/>).
/// </summary>
public interface ITenantOwned
{
    Guid OrgId { get; }
}
