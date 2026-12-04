namespace InterviewScheduler.Domain;

public sealed class Candidate(Guid id, Guid orgId, string name, string? email, string? phone) : ITenantOwned
{
    public Guid Id { get; private set; } = id;

    public Guid OrgId { get; private set; } = orgId;

    public string Name { get; private set; } = name;

    public string? Email { get; private set; } = email;

    public string? Phone { get; private set; } = phone;

    /// <summary>
    /// Bumped by every booking for this candidate and checked as a concurrency token when saved, exactly like
    /// <see cref="User.ScheduleVersion"/> for the interviewer: two overlapping bookings for the same candidate
    /// cannot both commit on the strength of the same overlap check.
    /// </summary>
    public int ScheduleVersion { get; private set; }

    /// <summary>Marks the candidate's schedule as changed by the booking being saved. See <see cref="ScheduleVersion"/>.</summary>
    public void ReserveSchedule() => ScheduleVersion++;

    /// <summary>Records the contact details captured when an interview is booked.</summary>
    public void UpdateContactDetails(string email, string phone)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);
        Email = email.Trim();
        Phone = phone.Trim();
    }
}
