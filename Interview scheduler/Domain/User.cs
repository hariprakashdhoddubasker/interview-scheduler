namespace InterviewScheduler.Domain;

public enum UserRole
{
    Recruiter = 1,
    Interviewer = 2,
    HiringManager = 3,
}

/// <summary>What each role may do. The one place these rules live.</summary>
public static class UserRoleRules
{
    /// <summary>Recruiters and hiring managers book interviews.</summary>
    public static bool CanBookInterviews(this UserRole role) => role is UserRole.Recruiter or UserRole.HiringManager;

    /// <summary>Interviewers and hiring managers conduct them.</summary>
    public static bool CanInterview(this UserRole role) => role is UserRole.Interviewer or UserRole.HiringManager;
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

    /// <summary>
    /// Bumped by every booking for this user as interviewer, and checked as a concurrency token when saved.
    /// Two bookings for the same interviewer therefore cannot both commit on the strength of the same
    /// overlap check: the second fails and is retried against the first one's result.
    /// </summary>
    public int ScheduleVersion { get; private set; }

    /// <summary>Marks the interviewer's schedule as changed by the booking being saved. See <see cref="ScheduleVersion"/>.</summary>
    public void ReserveSchedule() => ScheduleVersion++;
}
