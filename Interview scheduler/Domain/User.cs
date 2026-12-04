namespace InterviewScheduler.Domain;

public enum UserRole
{
    Recruiter = 1,
    Interviewer = 2,
    HiringManager = 3,
}

/// <summary>
/// A signed-in member of an organisation. Name, Email and Phone are not in the minimal data model,
/// but the hiring manager has to be reachable by email and SMS, and the interviewer has to be shown by name.
/// </summary>
public sealed class User(Guid id, Guid orgId, string name, UserRole role, string email, string? phone) : ITenantOwned
{
    public Guid Id { get; private set; } = id;

    public Guid OrgId { get; private set; } = orgId;

    public string Name { get; private set; } = name;

    public UserRole Role { get; private set; } = role;

    public string Email { get; private set; } = email;

    public string? Phone { get; private set; } = phone;
}
