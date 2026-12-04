using System.Security.Claims;
using System.Text.Encodings.Web;
using InterviewScheduler.Tenancy;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Auth;

/// <summary>
/// DEVELOPMENT ONLY. Signs the caller in from the X-Org-Id and X-User-Id headers, standing in for the
/// upstream sign-in. Program.cs refuses to start with it outside the Development environment.
/// </summary>
public sealed class DevelopmentHeaderAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "DevelopmentHeaders";
    public const string OrgIdHeader = "X-Org-Id";
    public const string UserIdHeader = "X-User-Id";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var orgId = Request.Headers[OrgIdHeader].ToString();
        var userId = Request.Headers[UserIdHeader].ToString();

        if (string.IsNullOrEmpty(orgId) && string.IsNullOrEmpty(userId))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        if (!Guid.TryParse(orgId, out _) || !Guid.TryParse(userId, out _))
        {
            return Task.FromResult(AuthenticateResult.Fail($"{OrgIdHeader} and {UserIdHeader} must both be GUIDs."));
        }

        var identity = new ClaimsIdentity(
            [new Claim(TenantClaimTypes.OrgId, orgId), new Claim(TenantClaimTypes.UserId, userId)],
            SchemeName);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
