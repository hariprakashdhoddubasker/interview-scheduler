using System.Security.Claims;

namespace InterviewScheduler.Tenancy;

/// <summary>Claims the upstream sign-in puts on the token.</summary>
public static class TenantClaimTypes
{
    public const string OrgId = "org_id";

    public const string UserId = "sub";

    /// <summary>
    /// Reads the tenant from a signed-in principal. Returns null when either claim is missing or not a GUID,
    /// so a token without a tenant never reaches the data.
    /// </summary>
    public static TenantContext? ToTenantContext(this ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        // JwtBearer maps "sub" to NameIdentifier unless inbound claim mapping is turned off: accept both.
        var userIdValue = principal.FindFirstValue(UserId) ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);

        return Guid.TryParse(principal.FindFirstValue(OrgId), out var orgId) && orgId != Guid.Empty
            && Guid.TryParse(userIdValue, out var userId) && userId != Guid.Empty
                ? new TenantContext(orgId, userId)
                : null;
    }
}
