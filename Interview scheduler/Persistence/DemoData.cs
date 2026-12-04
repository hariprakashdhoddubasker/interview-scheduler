using InterviewScheduler.Domain;
using InterviewScheduler.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace InterviewScheduler.Persistence;

/// <summary>Fixed demo data for local development, so requests can be tried by hand (see the .http file).</summary>
public static class DemoData
{
    public static readonly Guid AcmeOrgId = Guid.Parse("a0000000-0000-0000-0000-000000000001");
    public static readonly Guid AcmeRecruiterId = Guid.Parse("a0000000-0000-0000-0000-000000000011");
    public static readonly Guid AcmeInterviewerId = Guid.Parse("a0000000-0000-0000-0000-000000000012");
    public static readonly Guid AcmeHiringManagerId = Guid.Parse("a0000000-0000-0000-0000-000000000013");
    public static readonly Guid AcmeCandidateId = Guid.Parse("a0000000-0000-0000-0000-000000000021");

    public static readonly Guid GlobexOrgId = Guid.Parse("b0000000-0000-0000-0000-000000000001");
    public static readonly Guid GlobexRecruiterId = Guid.Parse("b0000000-0000-0000-0000-000000000011");
    public static readonly Guid GlobexHiringManagerId = Guid.Parse("b0000000-0000-0000-0000-000000000013");
    public static readonly Guid GlobexCandidateId = Guid.Parse("b0000000-0000-0000-0000-000000000021");

    public static async Task SeedAsync(IServiceProvider scopedServices, CancellationToken cancellationToken = default)
    {
        var db = scopedServices.GetRequiredService<SchedulerDbContext>();
        var tenants = scopedServices.GetRequiredService<ITenantContextAccessor>();

        if (await db.Organisations.AnyAsync(cancellationToken))
        {
            return;
        }

        db.Organisations.AddRange(new Organisation(AcmeOrgId, "Acme"), new Organisation(GlobexOrgId, "Globex"));
        await db.SaveChangesAsync(cancellationToken);

        using (tenants.BeginScope(new TenantContext(AcmeOrgId, AcmeRecruiterId)))
        {
            db.Users.AddRange(
                new User(AcmeRecruiterId, AcmeOrgId, "Riya Recruiter", UserRole.Recruiter, "riya@acme.example", null),
                new User(AcmeInterviewerId, AcmeOrgId, "Ivan Interviewer", UserRole.Interviewer, "ivan@acme.example", null),
                new User(AcmeHiringManagerId, AcmeOrgId, "Hana Manager", UserRole.HiringManager, "hana@acme.example", "+447700900001"));
            db.Candidates.Add(new Candidate(AcmeCandidateId, AcmeOrgId, "Carl Candidate", null, null));
            await db.SaveChangesAsync(cancellationToken);
        }

        using (tenants.BeginScope(new TenantContext(GlobexOrgId, GlobexRecruiterId)))
        {
            db.Users.AddRange(
                new User(GlobexRecruiterId, GlobexOrgId, "Gus Recruiter", UserRole.Recruiter, "gus@globex.example", null),
                new User(GlobexHiringManagerId, GlobexOrgId, "Gina Manager", UserRole.HiringManager, "gina@globex.example", "+447700900002"));
            db.Candidates.Add(new Candidate(GlobexCandidateId, GlobexOrgId, "Gail Candidate", null, null));
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
