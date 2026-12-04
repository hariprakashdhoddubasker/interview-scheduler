namespace InterviewScheduler.Domain;

public sealed class Candidate(Guid id, Guid orgId, string name, string? email, string? phone) : ITenantOwned
{
    public Guid Id { get; private set; } = id;

    public Guid OrgId { get; private set; } = orgId;

    public string Name { get; private set; } = name;

    public string? Email { get; private set; } = email;

    public string? Phone { get; private set; } = phone;

    /// <summary>Records the contact details captured when an interview is booked.</summary>
    public void UpdateContactDetails(string email, string phone)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(phone);
        Email = email.Trim();
        Phone = phone.Trim();
    }
}
