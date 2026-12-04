using InterviewScheduler.Domain;
using InterviewScheduler.Persistence;
using InterviewScheduler.Tenancy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace InterviewScheduler.Auth;

public static class AuthorizationPolicies
{
    /// <summary>A signed-in recruiter or hiring manager of the organisation on their token.</summary>
    public const string BookInterviews = "BookInterviews";
}

public sealed class CanBookInterviewsRequirement : IAuthorizationRequirement;

/// <summary>
/// Reads the caller's role from the Users table, not from the token. The token is trusted for who the caller is
/// (sub) and which organisation they act in (org_id); what they may do in this service is this service's data:
/// a role change takes effect on the next request rather than when the token expires, and the identity provider
/// does not have to know this service's roles.
/// </summary>
internal sealed class CanBookInterviewsHandler(SchedulerDbContext db) : AuthorizationHandler<CanBookInterviewsRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context, CanBookInterviewsRequirement requirement)
    {
        var tenant = context.User.ToTenantContext();
        if (tenant is null)
        {
            return;
        }

        // The query filter limits this to the token's organisation, so a user id from another organisation finds nothing.
        var role = await db.Users.AsNoTracking()
            .Where(u => u.Id == tenant.UserId)
            .Select(u => (UserRole?)u.Role)
            .SingleOrDefaultAsync();

        if (role?.CanBookInterviews() == true)
        {
            context.Succeed(requirement);
        }
    }
}
